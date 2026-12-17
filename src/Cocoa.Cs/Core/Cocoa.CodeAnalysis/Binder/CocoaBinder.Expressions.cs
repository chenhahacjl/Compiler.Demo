using Cocoa.CodeAnalysis.Lowering;
using CoreSyntaxNodes = Cocoa.CodeAnalysis.Syntax.Nodes;
using Cocoa.CodeAnalysis.Binder;
using Cocoa.CodeAnalysis.Serialization;
using Cocoa.CodeAnalysis.Symbols;
using Cocoa.CodeAnalysis.Syntax;
using Cocoa.CodeAnalysis.Syntax.Nodes;
using Cocoa.CodeAnalysis.Syntax.Green;
using CoreSyntax = Cocoa.CodeAnalysis.Syntax;
using Cocoa.Text;
using Cocoa.CodeAnalysis.Bound;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace Cocoa.CodeAnalysis.Binder
{
    /// <summary>
    /// Partial member surface of the binder.
    /// </summary>
    public partial class CocoaBinder
    {
        private BoundExpression CreateFunctionValue(CoreSyntax.SyntaxNode syntax, BoundExpression? receiver, FunctionSymbol function)
        {
            if (function.Parameters.Any(p => p.IsByRef))
            {
                _diagnostics.ReportFunctionTypeByRefParameter(syntax.Location);
                return new BoundErrorExpression(syntax);
            }

            var parameterTypes = function.Parameters.Select(p => p.Type).ToImmutableArray();
            var functionType = FunctionTypeSymbol.Get(parameterTypes, function.ReturnType);

            return new BoundFunctionValueExpression(syntax, function, receiver, body: null, functionType);
        }

        /// <summary>
        /// Lambda 提升（6e-M22 C4）：`(x: int) =&gt; expr|block` → 合成静态方法符号 + 已绑定体随函数值携带
        /// （BindProgram 后处理入 Functions 清单）。显式参数类型直接落签名；隐式参数须有目标函数类型
        /// （期望类型经 <see cref="BindConversion"/> 钩子下推）；无目标且含隐式参数报诊断。
        /// </summary>
        private BoundExpression BindLambdaExpression(LambdaExpressionSyntax syntax, FunctionTypeSymbol? expectedType)
        {
            if (!syntax.HasExplicitParameterTypes && expectedType == null)
            {
                _diagnostics.ReportError(syntax.Location, "隐式类型 lambda 参数需要目标函数类型（如赋值/传参位置），当前上下文无法推导；请显式标注参数类型。");
                return new BoundErrorExpression(syntax);
            }

            if (expectedType != null && syntax.Parameters.Count != expectedType.ParameterTypes.Length)
            {
                _diagnostics.ReportError(syntax.Location, $"lambda 参数数 {syntax.Parameters.Count} 与目标函数类型的 {expectedType.ParameterTypes.Length} 不符。");
                return new BoundErrorExpression(syntax);
            }

            var parameterSymbols = ImmutableArray.CreateBuilder<ParameterSymbol>();
            var parameterTypes = ImmutableArray.CreateBuilder<TypeSymbol>();
            for (var i = 0; i < syntax.Parameters.Count; i++)
            {
                var parameterSyntax = syntax.Parameters[i];
                var parameterType = parameterSyntax.Type.Identifier.IsMissing
                    ? expectedType!.ParameterTypes[i]
                    : BindTypeClause(parameterSyntax.Type);

                if (parameterType == null)
                {
                    return new BoundErrorExpression(syntax);
                }

                parameterTypes.Add(parameterType);
                parameterSymbols.Add(new ParameterSymbol(parameterSyntax.Identifier.Text, parameterType, i));
            }

            // 体绑定：子作用域声明参数（沿用当前 CocoaBinder 上下文——类/静态/别名等语义一致）
            var lambdaOuterScope = _scopeStack.Save();
            _scopeStack.Push();
            foreach (var parameter in parameterSymbols)
            {
                _scope.TryDeclareVariable(parameter);
            }

            _lambdaBodyDepth++;

            BoundBlockStatement body;
            TypeSymbol returnType;

            try
            {
                if (syntax.Body is BlockStatementSyntax blockSyntax)
                {
                    body = (BoundBlockStatement)BindStatement(blockSyntax);
                    returnType = InferLambdaReturnType(body, syntax);
                }
                else
                {
                    var expression = BindExpression((ExpressionSyntax)syntax.Body);
                    if (expression.Type == TypeSymbol.Error)
                    {
                        return new BoundErrorExpression(syntax);
                    }

                    returnType = expression.Type;
                    if (returnType != TypeSymbol.Void)
                    {
                        var returnStatement = new BoundReturnStatement(syntax.Body, expression);
                        body = new BoundBlockStatement(syntax.Body, ImmutableArray.Create<BoundStatement>(returnStatement));
                    }
                    else
                    {
                        var expressionStatement = new BoundExpressionStatement(syntax.Body, expression);
                        body = new BoundBlockStatement(syntax.Body, ImmutableArray.Create<BoundStatement>(expressionStatement));
                    }
                }
            }
            finally
            {
                _lambdaBodyDepth--;
                _scopeStack.Restore(lambdaOuterScope);
            }

            if (expectedType != null && returnType != expectedType.ReturnType &&
                Conversion.Classify(returnType, expectedType.ReturnType) is { Exists: true } conversion && !conversion.IsIdentity)
            {
                // 返回类型可（显式）转换到目标时自动补转换节点
                body = ConvertLambdaBodyReturns(body, expectedType.ReturnType, syntax);
                returnType = expectedType.ReturnType;
            }
            else if (returnType != expectedType?.ReturnType && expectedType != null)
            {
                _diagnostics.ReportCannotConvert(syntax.Location, returnType, expectedType.ReturnType);
                return new BoundErrorExpression(syntax);
            }

            // 6e-M22：void lambda 体尾部补隐式 return（与 BuildFunctionBody 的 Lowerer 行为对齐）
            if (returnType == TypeSymbol.Void)
            {
                var voidReturn = new BoundReturnStatement(syntax.Body, null);
                body = new BoundBlockStatement(body.Syntax, body.Statements.Add(voidReturn));
            }

            var sequence = System.Threading.Interlocked.Increment(ref _lambdaGlobalSequence);
            var functionName = $"__Lambda${sequence}";

            // 捕获分析（6e-M22 C5）：遍历体引用 → 外层局部/参数 = 捕获集；
            // 体内部声明的变量不属于捕获。this 捕获留 C5 后续。
            var ownSymbols = new HashSet<VariableSymbol>(parameterSymbols);
            var referencedVariables = new HashSet<VariableSymbol>();
            var declaredInBody = new HashSet<VariableSymbol>();
            CollectVariableUsage(body, referencedVariables, declaredInBody);

            var captures = new List<VariableSymbol>();
            foreach (var variable in referencedVariables)
            {
                if (ownSymbols.Contains(variable) || declaredInBody.Contains(variable))
                {
                    continue;
                }

                if (variable is GlobalVariableSymbol)
                {
                    continue; // 全局变量静态存储，无需环境承载
                }

                if (variable is ParameterSymbol { IsByRef: true } byRefParameter)
                {
                    _diagnostics.ReportCaptureOfByRefParameter(syntax.Location, byRefParameter.Name);
                    return new BoundErrorExpression(syntax);
                }

                captures.Add(variable);
            }

            FunctionSymbol? environmentOwner = null;
            NamedTypeSymbol? environmentClass = null;

            if (captures.Count > 0)
            {
                environmentOwner = _environmentOwner ?? _function;

                if (environmentOwner == null || environmentOwner.IsLambda)
                {
                    _diagnostics.ReportError(syntax.Location, "lambda 捕获需要宿主函数上下文（顶层脚本暂不支持）。");
                    return new BoundErrorExpression(syntax);
                }

                if (!_environmentClasses.TryGetValue(environmentOwner, out environmentClass))
                {
                    environmentClass = new NamedTypeSymbol($"__Env_{environmentOwner.Name}", string.Empty, Visibility.Private, declaration: null)
                    {
                        BaseType = NamedTypeSymbol.SystemObject,
                    };
                    _environmentClasses[environmentOwner] = environmentClass;
                }

                foreach (var captured in captures)
                {
                    captured.IsCaptured = true;
                    // 6e-M25 阶段 5：同一宿主函数的多个 lambda 捕获同名变量 → 环境类字段去重（字段按名承载捕获）。
                    if (!environmentClass.Fields.Any(f => f.Name == captured.Name))
                    {
                        environmentClass.AddField(new FieldSymbol(captured.Name, captured.Type, Visibility.Public, environmentClass));
                    }
                }

                environmentOwner.CapturedVariables ??= new List<VariableSymbol>();
                foreach (var captured in captures)
                {
                    if (!environmentOwner.CapturedVariables.Contains(captured))
                    {
                        environmentOwner.CapturedVariables.Add(captured);
                    }
                }

                environmentOwner.EnvironmentClass = environmentClass;
            }

            var function = new FunctionSymbol(functionName, parameterSymbols.ToImmutable(), returnType, declaration: null, syntax: syntax, containingClass: _currentClass, visibility: Visibility.Private)
            {
                IsStatic = true,
                EnvironmentOwner = environmentOwner,
                IsLambdaWithEnvironment = environmentClass != null,
                IsLambda = true,
                EnvironmentClass = environmentClass,
            };

            var computedType = FunctionTypeSymbol.Get(parameterTypes.ToImmutable(), returnType);
            return new BoundFunctionValueExpression(syntax, function, receiver: null, body, computedType, environmentClass);
        }

        /// <summary>局部函数声明（语言后置件）：降级为具名函数值（闭包 lambda），可捕获外层变量；非递归（体引用本名未声明 → 诊断）。</summary>
        private BoundStatement BindLocalFunctionDeclaration(LocalFunctionDeclarationStatementSyntax syntax)
        {
            var decl = syntax.Declaration;
            var name = decl.Identifier.Text;

            var parameterSymbols = ImmutableArray.CreateBuilder<ParameterSymbol>();
            var parameterTypes = ImmutableArray.CreateBuilder<TypeSymbol>();
            for (var i = 0; i < decl.Parameters.Count; i++)
            {
                var p = decl.Parameters[i];
                var parameterType = BindTypeClause(p.Type);
                if (parameterType == null)
                {
                    return new BoundNopStatement(syntax);
                }

                parameterTypes.Add(parameterType);
                parameterSymbols.Add(new ParameterSymbol(p.Identifier.Text, parameterType, i));
            }

            var returnType = decl.Type == null ? TypeSymbol.Void : BindTypeClause(decl.Type);
            if (returnType == null)
            {
                return new BoundNopStatement(syntax);
            }

            var outerScope = _scopeStack.Save();
            _scopeStack.Push();
            foreach (var parameter in parameterSymbols)
            {
                _scope.TryDeclareVariable(parameter);
            }

            _lambdaBodyDepth++;

            BoundBlockStatement body;
            try
            {
                body = (BoundBlockStatement)BindStatement(decl.Body!);
            }
            finally
            {
                _lambdaBodyDepth--;
                _scopeStack.Restore(outerScope);
            }

            // 捕获分析（同 lambda）：外层局部/参数 = 捕获；递归引用本名 → 未声明诊断（非递归支持）
            var ownSymbols = new HashSet<VariableSymbol>(parameterSymbols);
            var referencedVariables = new HashSet<VariableSymbol>();
            var declaredInBody = new HashSet<VariableSymbol>();
            CollectVariableUsage(body, referencedVariables, declaredInBody);

            var captures = new List<VariableSymbol>();
            foreach (var variable in referencedVariables)
            {
                if (ownSymbols.Contains(variable) || declaredInBody.Contains(variable))
                {
                    continue;
                }

                if (variable is GlobalVariableSymbol)
                {
                    continue;
                }

                captures.Add(variable);
            }

            FunctionSymbol? environmentOwner = null;
            NamedTypeSymbol? environmentClass = null;
            if (captures.Count > 0)
            {
                environmentOwner = _environmentOwner ?? _function;
                if (environmentOwner == null || environmentOwner.IsLambda)
                {
                    _diagnostics.ReportError(syntax.Location, "局部函数捕获需要宿主函数上下文（顶层脚本暂不支持）。");
                    return new BoundNopStatement(syntax);
                }

                if (!_environmentClasses.TryGetValue(environmentOwner, out environmentClass))
                {
                    environmentClass = new NamedTypeSymbol($"__Env_{environmentOwner.Name}", string.Empty, Visibility.Private, declaration: null)
                    {
                        BaseType = NamedTypeSymbol.SystemObject,
                    };
                    _environmentClasses[environmentOwner] = environmentClass;
                }

                foreach (var captured in captures)
                {
                    captured.IsCaptured = true;
                    if (!environmentClass.Fields.Any(f => f.Name == captured.Name))
                    {
                        environmentClass.AddField(new FieldSymbol(captured.Name, captured.Type, Visibility.Public, environmentClass));
                    }
                }

                environmentOwner.CapturedVariables ??= new List<VariableSymbol>();
                foreach (var captured in captures)
                {
                    if (!environmentOwner.CapturedVariables.Contains(captured))
                    {
                        environmentOwner.CapturedVariables.Add(captured);
                    }
                }

                environmentOwner.EnvironmentClass = environmentClass;
            }

            var uniqueName = $"__Local_{(_function?.Name ?? "main")}_{name}";
            var function = new FunctionSymbol(uniqueName, parameterSymbols.ToImmutable(), returnType, declaration: null, syntax: syntax, containingClass: _currentClass, visibility: Visibility.Private)
            {
                IsStatic = true,
                EnvironmentOwner = environmentOwner,
                IsLambdaWithEnvironment = environmentClass != null,
                IsLambda = true,
                EnvironmentClass = environmentClass,
            };

            var functionType = FunctionTypeSymbol.Get(parameterTypes.ToImmutable(), returnType);
            var localVar = new LocalVariableSymbol(name, isReadOnly: false, functionType, constant: null);
            if (!_scope.TryDeclareVariable(localVar))
            {
                _diagnostics.ReportSymbolAlreadyDeclared(decl.Identifier.Location, name);
                return new BoundNopStatement(syntax);
            }

            var value = new BoundFunctionValueExpression(syntax, function, receiver: null, body, functionType, environmentClass);
            return new BoundVariableDeclaration(syntax, localVar, value);
        }

        /// <summary>遍历绑定树收集变量引用与体内声明（6e-M22 C5 捕获分析用）。</summary>
        private static void CollectVariableUsage(BoundNode node, HashSet<VariableSymbol> references, HashSet<VariableSymbol> declarations)
        {
            switch (node)
            {
                case BoundVariableExpression variableExpression:
                    references.Add(variableExpression.Variable);
                    break;
                case BoundAssignmentExpression assignment:
                    references.Add(assignment.Variable);
                    break;
                case BoundCompoundAssignmentExpression compoundAssignment:
                    references.Add(compoundAssignment.Variable);
                    break;
                case BoundVariableDeclaration declaration:
                    declarations.Add(declaration.Variable);
                    references.Add(declaration.Variable); // 初始化器读旧值场景
                    break;
            }

            foreach (var child in Compilation.BoundChildren(node))
            {
                CollectVariableUsage(child, references, declarations);
            }
        }

        /// <summary>
        /// Lambda return type inference (1b/B2): recursive via Compilation.BoundChildren.
        /// BoundChildren does not descend into nested lambda bodies (FunctionValueExpression
        /// only exposes its Receiver), so inner returns never leak into outer inference.
        /// </summary>
        private static TypeSymbol InferLambdaReturnType(BoundBlockStatement body, LambdaExpressionSyntax syntax)
        {
            var found = FindReturnType(body);
            return found ?? TypeSymbol.Void;

            static TypeSymbol? FindReturnType(BoundNode node)
            {
                if (node is BoundReturnStatement { Expression: { } expression } &&
                    expression.Type != TypeSymbol.Void)
                {
                    return expression.Type;
                }

                foreach (var child in Compilation.BoundChildren(node))
                {
                    var nested = FindReturnType(child);
                    if (nested != null)
                    {
                        return nested;
                    }
                }

                return null;
            }
        }

        /// <summary>
        /// Convert all value-carrying returns in the block body to the target return type
        /// (expression bodies are handled before synthesis). 1b/B2: rewrite recursively via
        /// BoundTreeRewriter so returns in nested blocks convert too; the rewriter does not
        /// descend into nested lambda bodies, so inner lambda returns are never converted
        /// against the outer target type.
        /// </summary>
        private BoundBlockStatement ConvertLambdaBodyReturns(BoundBlockStatement body, TypeSymbol targetType, CoreSyntax.SyntaxNode syntax)
        {
            var converter = new LambdaReturnConverter(this, targetType);
            var converted = converter.RewriteStatement(body);
            return converted == body ? body : (BoundBlockStatement)converted;
        }

        private sealed class LambdaReturnConverter : BoundTreeRewriter
        {
            private readonly CocoaBinder _binder;
            private readonly TypeSymbol _targetType;

            public LambdaReturnConverter(CocoaBinder binder, TypeSymbol targetType)
            {
                _binder = binder;
                _targetType = targetType;
            }

            protected override BoundStatement RewriteReturnStatement(BoundReturnStatement node)
            {
                if (node.Expression is { } expression && expression.Type != _targetType)
                {
                    var converted = _binder.BindConversion(node.Syntax.Location, expression, _targetType);
                    return new BoundReturnStatement(node.Syntax, converted);
                }

                return node;
            }
        }

        private BoundExpression BindAssignmentExpression(AssignmentExpressionSyntax syntax)
        {
            var boundTarget = BindExpression(syntax.Target);
            // 集合表达式目标类型推断：`xs = [1, 2, 3]`（简单变量 / 数组元素赋值）。
            // 复合赋值（+= 等）不适用——右侧不是目标类型。
            TypeSymbol? simpleTargetType = syntax.AssignmentToken.Kind == CoreSyntax.SyntaxKind.EqualsToken
                ? boundTarget switch
                {
                    BoundVariableExpression assignVarTarget => assignVarTarget.Variable.Type,
                    BoundElementAccessExpression assignElemTarget when assignElemTarget.Target.Type != TypeSymbol.String => assignElemTarget.Type,
                    _ => (TypeSymbol?)null,
                }
                : null;
            var boundExpression = simpleTargetType is ArrayTypeSymbol arrayTarget && syntax.Expression is CollectionExpressionSyntax collection
                ? BindCollectionExpression(collection, arrayTarget.ElementType)
                : BindExpression(syntax.Expression);

            // 属性写：obj.Name = v → set_Name(v)
            if (boundTarget is BoundMemberCallExpression propertyGetCall &&
                propertyGetCall.Method != null &&
                propertyGetCall.Method.Name.StartsWith("get_"))
            {
                var propertyName = propertyGetCall.Method.Name.Substring(4);
                var property = propertyGetCall.Method.ContainingClass!.GetProperty(propertyName);
                if (property?.Setter != null && syntax.AssignmentToken.Kind == CoreSyntax.SyntaxKind.EqualsToken)
                {
                    if (!IsAccessibleMember(property.Setter.Visibility, property.Setter.ContainingClass!))
                    {
                        _diagnostics.ReportCannotAccessMember(syntax.AssignmentToken.Location, propertyName, property.Setter.Visibility);
                        return new BoundErrorExpression(syntax);
                    }

                    if (property.Setter.IsInitAccessor && _function?.IsConstructor != true)
                    {
                        _diagnostics.ReportError(syntax.AssignmentToken.Location,
                            $"属性 '{propertyName}' 是 init 访问器，仅能在构造上下文中赋值。");
                        return new BoundErrorExpression(syntax);
                    }

                    var converted = BindConversion(syntax.Expression.Location, boundExpression, property.Type);
                    // 保留 getter 调用的实参（普通属性为空；索引器为 [下标]，须随 setter 透传），
                    // 否则 list[i] = v 会因丢失下标实参导致 set_Item 调用栈不平衡（InvalidProgramException）。
                    return new BoundMemberCallExpression(syntax, propertyGetCall.Expression, property.Setter.Name, propertyGetCall.Arguments.Add(converted), TypeSymbol.Void, property.Setter, propertyGetCall.IsBase);
                }

                _diagnostics.ReportCannotAssign(syntax.AssignmentToken.Location, propertyName);
                return new BoundErrorExpression(syntax);
            }

            // facade 属性写：obj.X = v → set_X(this, v)（getter 已降级为 BoundCallExpression，接收者作首参）
            if (boundTarget is BoundCallExpression facadeGetCall &&
                facadeGetCall.Function.Name.StartsWith("get_") &&
                facadeGetCall.Function.ContainingClass is NamedTypeSymbol fc && fc.IsFacadeClass)
            {
                var propertyName = facadeGetCall.Function.Name.Substring(4);
                var property = fc.GetProperty(propertyName);
                if (property?.Setter != null && syntax.AssignmentToken.Kind == CoreSyntax.SyntaxKind.EqualsToken)
                {
                    if (!IsAccessibleMember(property.Setter.Visibility, property.Setter.ContainingClass!))
                    {
                        _diagnostics.ReportCannotAccessMember(syntax.AssignmentToken.Location, propertyName, property.Setter.Visibility);
                        return new BoundErrorExpression(syntax);
                    }

                    if (property.Setter.IsInitAccessor && _function?.IsConstructor != true)
                    {
                        _diagnostics.ReportError(syntax.AssignmentToken.Location,
                            $"属性 '{propertyName}' 是 init 访问器，仅能在构造上下文中赋值。");
                        return new BoundErrorExpression(syntax);
                    }

                    var converted = BindConversion(syntax.Expression.Location, boundExpression, property.Type);
                    return new BoundCallExpression(syntax, property.Setter, facadeGetCall.Arguments.Add(converted));
                }

                _diagnostics.ReportCannotAssign(syntax.AssignmentToken.Location, propertyName);
                return new BoundErrorExpression(syntax);
            }

            if (boundTarget is BoundVariableExpression variableTarget)
            {
                var variable = variableTarget.Variable;

                if (variable.IsReadOnly)
                {
                    _diagnostics.ReportCannotAssign(syntax.AssignmentToken.Location, variable.Name);
                }

                if (syntax.AssignmentToken.Kind != CoreSyntax.SyntaxKind.EqualsToken)
                {
                    var equivalentOperatorTokenKind = CoreSyntax.SyntaxFacts.GetBinaryOperatorOfAssignmentOperator(syntax.AssignmentToken.Kind);
                    var boundOperator = BoundBinaryOperator.Bind(equivalentOperatorTokenKind, variable.Type, boundExpression.Type);

                    // 6e-M21 Phase 7：数值复合赋值走二元提升（x: i64 += 50 等），失败再报未定义
                    if (boundOperator == null && IsNumeric(variable.Type) && IsNumeric(boundExpression.Type))
                    {
                        var commonType = GetBinaryNumericResultType(variable.Type, boundExpression.Type, equivalentOperatorTokenKind);
                        if (commonType != null)
                        {
                            boundExpression = BindConversion(boundExpression.Syntax.Location, boundExpression, commonType, allowExplicit: false);
                            boundOperator = BoundBinaryOperator.Bind(equivalentOperatorTokenKind, commonType, commonType);
                        }
                    }

                    if (boundOperator == null)
                    {
                        // C# 复合赋值语义：无显式 `op_+=` 时用对应二元运算符脱糖（`x += y` → `x = x + y`）。
                        // 内建 miss 后回落用户定义 op_+/op_-（`Vec += Vec` 命中用户 `operator +`）。
                        var userDefined = TryBindUserDefinedCompoundFallback(equivalentOperatorTokenKind, variableTarget, boundExpression);
                        if (userDefined != null)
                        {
                            var assigned = BindConversion(syntax.Expression.Location, userDefined, variable.Type);
                            return new BoundAssignmentExpression(syntax, variable, assigned);
                        }

                        _diagnostics.ReportUndefinedBinaryOperator(syntax.AssignmentToken.Location, syntax.AssignmentToken.Text, variable.Type, boundExpression.Type);
                        return new BoundErrorExpression(syntax);
                    }

                    var convertedExpression = BindConversion(syntax.Expression.Location, boundExpression, variable.Type);

                    return new BoundCompoundAssignmentExpression(syntax, variable, boundOperator, convertedExpression);
                }
                else
                {
                    var convertedExpression = BindConversion(syntax.Expression.Location, boundExpression, variable.Type);

                    return new BoundAssignmentExpression(syntax, variable, convertedExpression);
                }
            }

            if (boundTarget is BoundElementAccessExpression elementTarget && elementTarget.Target.Type == TypeSymbol.String)
            {
                _diagnostics.ReportStringIndexNotAssignable(syntax.AssignmentToken.Location);
                return boundExpression;
            }

            if (boundTarget is BoundElementAccessExpression arrayElementTarget && syntax.AssignmentToken.Kind == CoreSyntax.SyntaxKind.EqualsToken)
            {
                var convertedExpression = BindConversion(syntax.Expression.Location, boundExpression, arrayElementTarget.Type);

                return new BoundElementAssignmentExpression(syntax, arrayElementTarget.Type, arrayElementTarget, convertedExpression);
            }

            // 索引器赋值：list[i] = x → set_Item（facade 经普通调用 → IL 直连 BCL；其余走 Cocoa 体）
            if (boundTarget is BoundMemberCallExpression mcIndexer && mcIndexer.Method?.ContainingProperty?.IsIndexer == true && syntax.AssignmentToken.Kind == CoreSyntax.SyntaxKind.EqualsToken)
            {
                var indexer = mcIndexer.Method.ContainingProperty!;
                if (indexer.Setter != null)
                {
                    var converted = BindConversion(syntax.Expression.Location, boundExpression, indexer.Type);
                    return new BoundMemberCallExpression(syntax, mcIndexer.Expression, "set_Item", mcIndexer.Arguments.Add(converted), TypeSymbol.Void, indexer.Setter);
                }

                _diagnostics.ReportCannotAssign(syntax.AssignmentToken.Location, "Item");
                return boundExpression;
            }

            if (boundTarget is BoundCallExpression bcIndexer && bcIndexer.Function.ContainingProperty?.IsIndexer == true && syntax.AssignmentToken.Kind == CoreSyntax.SyntaxKind.EqualsToken)
            {
                var indexer = bcIndexer.Function.ContainingProperty!;
                if (indexer.Setter != null)
                {
                    var converted = BindConversion(syntax.Expression.Location, boundExpression, indexer.Type);
                    return new BoundCallExpression(syntax, indexer.Setter, bcIndexer.Arguments.Add(converted));
                }

                _diagnostics.ReportCannotAssign(syntax.AssignmentToken.Location, "Item");
                return boundExpression;
            }

            if (boundTarget is BoundMemberAccessExpression memberTarget && memberTarget.Field != null &&
                (syntax.AssignmentToken.Kind == CoreSyntax.SyntaxKind.EqualsToken ||
                 syntax.AssignmentToken.Kind == CoreSyntax.SyntaxKind.PlusEqualsToken ||
                 syntax.AssignmentToken.Kind == CoreSyntax.SyntaxKind.MinusEqualsToken))
            {
                // 6e-M22 C5+ 多播：事件后备字段的 += / -= 已在语句级拦截（TryBindEventSubscription）；
                // 事件不能直接赋值（含 `=`），只能经订阅语法或类内触发。自定义事件访问器（add_X/remove_X）体内豁免
                //（访问器负责管理后备字段的存储）。
                if (IsEventBackingField(memberTarget.Field) && !IsInEventAccessor(memberTarget.Field))
                {
                    _diagnostics.ReportEventNotAValue(syntax.AssignmentToken.Location, memberTarget.Field.Name);
                    return new BoundErrorExpression(syntax);
                }

                if (!IsAccessibleMember(memberTarget.Field.Visibility, memberTarget.Field.ContainingClass))
                {
                    _diagnostics.ReportCannotAccessMember(syntax.AssignmentToken.Location, memberTarget.Field.Name, memberTarget.Field.Visibility);
                    return new BoundErrorExpression(syntax);
                }

                if (memberTarget.Field.IsReadonly && _function?.IsConstructor != true)
                {
                    _diagnostics.ReportCannotAssign(syntax.AssignmentToken.Location, memberTarget.Field.Name);
                    return new BoundErrorExpression(syntax);
                }

                var convertedExpression = BindConversion(syntax.Expression.Location, boundExpression, memberTarget.Type);

                return new BoundMemberAssignmentExpression(syntax, memberTarget.Target, memberTarget.Field, convertedExpression);
            }

            if (boundTarget.Type != TypeSymbol.Error)
            {
                _diagnostics.ReportCannotAssign(syntax.AssignmentToken.Location, boundTarget.Type.Name);
            }

            return boundExpression;
        }

        private BoundExpression BindPostfixIncrementExpression(PostfixIncrementExpressionSyntax syntax)
        {
            return BindIncrementOrDecrement(syntax, syntax.Operand, syntax.OperatorToken);
        }

        private BoundExpression BindIncrementOrDecrement(CoreSyntax.SyntaxNode syntax, ExpressionSyntax operandSyntax, CoreSyntax.SyntaxToken operatorToken)
        {
            var boundTarget = BindExpression(operandSyntax);

            if (boundTarget is BoundVariableExpression variableTarget)
            {
                var variable = variableTarget.Variable;

                if (variable.IsReadOnly)
                {
                    _diagnostics.ReportCannotAssign(operatorToken.Location, variable.Name);
                }

                // x++/++x → x = x + 1；x--/--x → x = x - 1
                // 内建优先；用户定义 `op_+`/`op_-` 回落（C# §12.21.2 语义：无显式复合赋值运算符时按 `x = x op 1` 脱糖）
                var operatorTokenKind = operatorToken.Kind == CoreSyntax.SyntaxKind.PlusPlusToken
                    ? CoreSyntax.SyntaxKind.PlusToken
                    : CoreSyntax.SyntaxKind.MinusToken;
                var boundOperator = BoundBinaryOperator.Bind(operatorTokenKind, variable.Type, variable.Type);

                BoundBinaryOperator? userDefined = null;
                if (boundOperator == null)
                {
                    var declaredKind = OperatorNames.FromToken(operatorTokenKind);
                    if (declaredKind.HasValue)
                    {
                        var method = _operators.ResolveBinary(declaredKind.Value, variable.Type, TypeSymbol.Int32);
                        if (method != null)
                        {
                            userDefined = BoundBinaryOperator.ForUserDefined(
                                BoundBinaryOperator.Translate(operatorTokenKind),
                                variable.Type,
                                TypeSymbol.Int32,
                                OperatorNames.IsComparison(declaredKind.Value) ? TypeSymbol.Boolean : method.ReturnType,
                                method);
                        }
                    }
                }

                if (boundOperator == null && userDefined == null)
                {
                    _diagnostics.ReportUndefinedBinaryOperator(operatorToken.Location, operatorToken.Text, variable.Type, variable.Type);
                    return new BoundErrorExpression(syntax);
                }

                var one = new BoundLiteralExpression(syntax, 1);
                // 内建路径：常量 1 转换到左操作数类型；用户路径：op_+(T, i32) 右操作数保持 i32 字面量
                var right = boundOperator != null
                    ? BindConversion(operatorToken.Location, one, variable.Type)
                    : one;
                var binary = new BoundBinaryExpression(syntax, variableTarget, boundOperator ?? userDefined!, right);

                return new BoundAssignmentExpression(syntax, variable, binary);
            }

            if (boundTarget.Type != TypeSymbol.Error)
            {
                _diagnostics.ReportCannotAssign(operatorToken.Location, boundTarget.Type.Name);
            }

            return new BoundErrorExpression(syntax);
        }

        private BoundExpression BindArrayCreationExpression(ArrayCreationExpressionSyntax syntax)
        {
            var elementType = LookupType(syntax.Identifier.Text);
            if (elementType == null)
            {
                _diagnostics.ReportUndefinedType(syntax.Identifier.Location, syntax.Identifier.Text);
                return new BoundErrorExpression(syntax);
            }

            var arrayType = TypeSymbol.ArrayOf(elementType);
            BoundExpression length;
            var initializers = ImmutableArray.CreateBuilder<BoundExpression>();

            if (syntax.Size != null)
            {
                length = BindExpression(syntax.Size);
                if (length.Type != TypeSymbol.Error && length.Type != TypeSymbol.Int32)
                {
                    _diagnostics.ReportCannotConvert(syntax.Size.Location, length.Type, TypeSymbol.Int32);
                    length = new BoundErrorExpression(syntax.Size);
                }
            }
            else
            {
                length = new BoundLiteralExpression(syntax, syntax.Elements.Count);
            }

            foreach (var elementSyntax in syntax.Elements)
            {
                var element = BindConversion(elementSyntax.Location, BindExpression(elementSyntax), elementType);
                initializers.Add(element);
            }

            return new BoundArrayCreationExpression(syntax, arrayType, length, initializers.ToImmutable());
        }

        /// <summary>元组（语言后置件）：合成 `__Tuple_N` 类型（Item1..ItemN 公共字段 + 参数构造器），复用对象创建。
        /// 合成构造器体：p1→Item1、p2→Item2、…（无源码 Declaration，经 _tupleCtorBodies 注入 BoundProgram）。</summary>
        private NamedTypeSymbol GetOrCreateTupleType(ImmutableArray<TypeSymbol> elementTypes, CoreSyntax.SyntaxNode syntax)
        {
            var key = string.Join(",", elementTypes.Select(t => t.Name));
            if (_tupleTypes.TryGetValue(key, out var existing))
            {
                return existing;
            }

            // 阶段 3：优先 SDK System.ValueTuple<T1..Tn>（值语义，对齐 C#）。
            var genericDefinition = LookupType("ValueTuple", elementTypes.Length) as NamedTypeSymbol;
            if (genericDefinition != null && genericDefinition.IsGenericDefinition && genericDefinition.TypeParameters.Length == elementTypes.Length)
            {
                var sdkTuple = GenericTypeInstantiator.Instantiate(genericDefinition, elementTypes.ToImmutableArray());
                _tupleTypes[key] = sdkTuple;
                return sdkTuple;
            }

            var tupleType = new NamedTypeSymbol($"__Tuple_{string.Join("_", elementTypes.Select(t => t.Name))}", string.Empty, Visibility.Public, declaration: null);
            for (var i = 0; i < elementTypes.Length; i++)
            {
                tupleType.AddField(new FieldSymbol($"Item{i + 1}", elementTypes[i], Visibility.Public, tupleType));
            }

            var parameters = ImmutableArray.CreateBuilder<ParameterSymbol>();
            for (var i = 0; i < elementTypes.Length; i++)
            {
                parameters.Add(new ParameterSymbol($"p{i + 1}", elementTypes[i], i));
            }

            var ctor = new FunctionSymbol(tupleType.Name, parameters.ToImmutable(), TypeSymbol.Void, containingClass: tupleType);
            ctor.IsConstructor = true;
            tupleType.AddMethod(ctor);

            var bodyStatements = ImmutableArray.CreateBuilder<BoundStatement>();
            var thisRef = new BoundThisExpression(syntax, tupleType);
            for (var i = 0; i < elementTypes.Length; i++)
            {
                var field = tupleType.GetField($"Item{i + 1}")!;
                var paramRef = new BoundVariableExpression(syntax, parameters[i]);
                var assignment = new BoundExpressionStatement(syntax, new BoundMemberAssignmentExpression(syntax, thisRef, field, paramRef));
                bodyStatements.Add(assignment);
            }

            var rawCtorBody = new BoundBlockStatement(syntax, bodyStatements.ToImmutable());
            _tupleCtorBodies[ctor] = LoweringPipeline.Lower(ctor, rawCtorBody, _diagnostics, returnCheckLocation: null);
            _tupleTypes[key] = tupleType;
            return tupleType;
        }

        private BoundExpression BindTupleExpression(TupleExpressionSyntax syntax)
        {
            var elements = ImmutableArray.CreateBuilder<BoundExpression>();
            foreach (var elementSyntax in syntax.Elements)
            {
                elements.Add(BindExpression(elementSyntax));
            }

            var tupleType = GetOrCreateTupleType(elements.Select(e => e.Type).ToImmutableArray(), syntax);
            var ctor = tupleType.Methods.FirstOrDefault(m => m.IsConstructor);
            return new BoundObjectCreationExpression(syntax, tupleType, elements.ToImmutable(), ctor);
        }

        private BoundExpression BindObjectCreationExpression(ObjectCreationExpressionSyntax syntax)
        {
            // 泛型对象创建（6e-M20）：`new Box<int>(…)` → 实例化类
            NamedTypeSymbol? classType;
            if (syntax.TypeArguments != null)
            {
                classType = BindGenericTypeName(syntax.Identifier, syntax.TypeArguments.Arguments) as NamedTypeSymbol;

                if (classType == null)
                {
                    return new BoundErrorExpression(syntax);
                }
            }
            else
            {
                classType = LookupType(syntax.Identifier.Text) as NamedTypeSymbol;
            }

            if (classType == null)
            {
                _diagnostics.ReportUndefinedType(syntax.Identifier.Location, syntax.Identifier.Text);
                return new BoundErrorExpression(syntax);
            }

            if (classType.IsStatic)
            {
                _diagnostics.ReportError(syntax.Identifier.Location, $"不能实例化静态类 '{classType.Name}'。");
                return new BoundErrorExpression(syntax);
            }

            if (classType.IsInterface)
            {
                _diagnostics.ReportError(syntax.Identifier.Location, $"不能实例化接口 '{classType.Name}'。");
                return new BoundErrorExpression(syntax);
            }

            if (classType.IsAbstract)
            {
                _diagnostics.ReportError(syntax.Identifier.Location, $"不能实例化抽象类 '{classType.Name}'。");
                return new BoundErrorExpression(syntax);
            }

            var arguments = ImmutableArray.CreateBuilder<BoundExpression>();

            foreach (var argumentSyntax in syntax.Arguments)
            {
                arguments.Add(BindExpression(argumentSyntax));
            }

            // Constructor overload resolution (1b/B10): candidates are ALL methods whose
            // name matches the class — incl. overloads, walked along the inheritance chain.
            // Two names must be probed for instantiated generics: InstantiatedTypeSymbol.Name
            // is the mangled name (GenericTypeInstantiator.MangledName), and constructor
            // clones are deliberately renamed to it (the compiler-wide ctor lookup convention,
            // see GenericTypeInstantiator.PopulateMembers nameOverride). Legacy constructors
            // declared as `function ClassName(...)` are NOT renamed (they never got the
            // IsConstructor flag), so they keep the generic definition's simple name. The old
            // singular GetMethod(classType.Name) missed the legacy form on instantiated types
            // and skipped validation entirely (new Foo(anything) passed unchecked).
            var definitionName = classType is InstantiatedTypeSymbol instantiatedType
                ? instantiatedType.GenericDefinition.Name
                : null;
            var ctors = classType.GetMethods(classType.Name);
            if (definitionName != null && definitionName != classType.Name)
            {
                ctors = ctors.AddRange(classType.GetMethods(definitionName));
            }

            ctors = ctors.Distinct().ToImmutableArray();
            var arityMatched = ctors.Where(c => ArgumentCountFits(c.Parameters, arguments.Count))
                                    .ToImmutableArray();
            FunctionSymbol? ctor;
            if (arityMatched.Length == 1)
            {
                ctor = arityMatched[0];
            }
            else if (arityMatched.Length > 1)
            {
                // 构造重载：按参数类型打分（与函数调用同一套规则：隐式转换罚分、唯一最佳/歧义）
                ctor = ResolveOverloadByScore(syntax.Identifier.Location, classType.Name, arityMatched, arguments.ToImmutable());
            }
            else
            {
                ctor = null;
                if (ctors.Length > 0 || arguments.Count > 0)
                {
                    var arities = string.Join("/", ctors.Select(c => c.Parameters.Length).Distinct().OrderBy(x => x));
                    _diagnostics.ReportError(
                        syntax.Identifier.Location,
                        arities.Length == 0
                            ? $"类 '{classType.Name}' 没有声明构造函数。"
                            : $"类 '{classType.Name}' 没有接受 {arguments.Count} 个参数的构造函数（可用元数：{arities}）。");
                    return new BoundErrorExpression(syntax);
                }
            }

            if (ctor != null)
            {
                if (!IsAccessibleMember(ctor.Visibility, ctor.ContainingClass!))
                {
                    _diagnostics.ReportCannotAccessMember(syntax.Identifier.Location, classType.Name, ctor.Visibility);
                    return new BoundErrorExpression(syntax);
                }

                if (!ArgumentCountFits(ctor.Parameters, arguments.Count))
                {
                    var expectedCount = MinArgumentCount(ctor.Parameters);
                    _diagnostics.ReportWrongArgumentCount(syntax.Identifier.Location, classType.Name, expectedCount, arguments.Count);
                    return new BoundErrorExpression(syntax);
                }
            }

            if (ctor != null)
            {
                var reorderedArguments = ReorderCallArguments(syntax, syntax.Arguments, arguments.ToImmutable(), ctor.Parameters, BindArgumentConversion);
                arguments = ImmutableArray.CreateBuilder<BoundExpression>();
                foreach (var reorderedArgument in reorderedArguments)
                {
                    arguments.Add(reorderedArgument);
                }
            }

            return new BoundObjectCreationExpression(syntax, classType, arguments.ToImmutable(), ctor);
        }

        /// <summary>
        /// with 表达式（C# 9，record 非破坏复制）：`p with { 字段 = 值, ... }`。
        /// 脱糖为接收者类的**位置参数构造器调用**——每参实参 = with 赋值覆盖值，否则接收者对应字段原值透传。
        /// 零新 Bound 节点、零后端发射改动；接收者限定为无副作用引用表达式（避免字段读取重复求值）。
        /// </summary>
        private BoundExpression BindWithExpression(WithExpressionSyntax syntax)
        {
            var receiver = BindExpression(syntax.Expression);

            // 接收者须为引用表达式：变量/参数/this/字段访问（脱糖引用接收者多次，禁止带副作用表达式）
            if (!(receiver is BoundVariableExpression || receiver is BoundThisExpression ||
                  (receiver is BoundMemberAccessExpression ma && ma.Field != null)))
            {
                _diagnostics.ReportError(syntax.Expression.Location,
                    "with 的接收者必须是简单表达式（变量/参数/this/字段访问）。");
                return new BoundErrorExpression(syntax);
            }

            if (receiver.Type is not NamedTypeSymbol classType ||
                classType.IsStatic || classType.IsInterface || classType.IsAbstract)
            {
                _diagnostics.ReportError(syntax.Location,
                    "with 的接收者必须是可实例化的类（record）。");
                return new BoundErrorExpression(syntax);
            }

            // 位置参数字段：非静态实例字段（record 展开为 public 字段，顺序与构造器参数一致）
            var fields = classType.Fields.Where(f => !f.IsStatic).ToImmutableArray();

            // 构造器：IsConstructor 标记的位置参数构造器（参数数 == 实例字段数，参数名 == 字段名）
            var ctor = classType.GetMethods(classType.Name)
                .FirstOrDefault(c => c.IsConstructor && c.Parameters.Length == fields.Length);
            if (ctor == null)
            {
                _diagnostics.ReportError(syntax.Location,
                    $"with 仅支持位置参数形式的 record（类 '{classType.Name}' 须有与实例字段一一对应的构造器）。");
                return new BoundErrorExpression(syntax);
            }

            // 校验参数名与字段名逐一对应（record 展开保证成立；普通类若巧合同名也可用）
            for (var i = 0; i < fields.Length; i++)
            {
                if (!string.Equals(ctor.Parameters[i].Name, fields[i].Name, StringComparison.Ordinal))
                {
                    _diagnostics.ReportError(syntax.Location,
                        $"with 仅支持位置参数形式的 record：构造器参数 '{ctor.Parameters[i].Name}' 与字段 '{fields[i].Name}' 不对应。");
                    return new BoundErrorExpression(syntax);
                }
            }

            // 解析 with 赋值：字段名 → 绑定值（类型转换到字段类型）
            var overrides = new BoundExpression?[fields.Length];
            var assigned = new bool[fields.Length];
            foreach (var assignment in syntax.Assignments)
            {
                if (assignment is not AssignmentExpressionSyntax assign ||
                    assign.Target is not NameExpressionSyntax name)
                {
                    _diagnostics.ReportError(assignment.Location,
                        "with 赋值项须为 `字段 = 值` 形式。");
                    continue;
                }

                var fieldIndex = -1;
                for (var i = 0; i < fields.Length; i++)
                {
                    if (string.Equals(fields[i].Name, name.IdentifierToken.Text, StringComparison.Ordinal))
                    {
                        fieldIndex = i;
                        break;
                    }
                }

                if (fieldIndex < 0)
                {
                    _diagnostics.ReportError(assign.Target.Location,
                        $"with 赋值目标 '{name.IdentifierToken.Text}' 不是 record '{classType.Name}' 的位置参数字段。");
                    continue;
                }

                var value = BindExpression(assign.Expression);
                overrides[fieldIndex] = BindConversion(assign.Expression.Location, value, fields[fieldIndex].Type);
                assigned[fieldIndex] = true;
            }

            // 组装构造器实参：with 赋值覆盖值，否则接收者字段原值透传
            var arguments = ImmutableArray.CreateBuilder<BoundExpression>();
            for (var i = 0; i < fields.Length; i++)
            {
                if (assigned[i])
                {
                    arguments.Add(overrides[i]!);
                }
                else
                {
                    if (!IsAccessibleMember(fields[i].Visibility, fields[i].ContainingClass))
                    {
                        _diagnostics.ReportError(syntax.Location,
                            $"with 读取字段 '{fields[i].Name}' 超出访问范围。");
                        return new BoundErrorExpression(syntax);
                    }

                    arguments.Add(new BoundMemberAccessExpression(syntax, fields[i].Type, receiver, fields[i].Name, fields[i]));
                }
            }

            return new BoundObjectCreationExpression(syntax, classType, arguments.ToImmutable(), ctor);
        }

        /// <summary>
        /// 集合表达式（C# 12）：`[1, 2, 3]` / `[..a, 4]`。降级为数组创建——
        /// 元素类型从首个非 spread 元素推导（空集合降级 i32[]）；`..x` spread 把 x（同元素数组）展开。
        /// </summary>
        private BoundExpression BindCollectionExpression(CollectionExpressionSyntax syntax)
            => BindCollectionExpression(syntax, targetElement: null);

        /// <summary>
        /// 目标类型已知（`T[] x = [...]` / `return [...]`）时按目标元素类型绑定；
        /// 否则沿用首个元素推断（空集合默认 i32[]）。
        /// </summary>
        private BoundExpression BindCollectionExpression(CollectionExpressionSyntax syntax, TypeSymbol? targetElement)
        {
            // 元素类型推导：目标类型优先；否则取首个字面元素类型（spread 元素按其数组元素类型）
            TypeSymbol? inferredElement = targetElement;
            if (inferredElement == null)
            {
                foreach (var elementSyntax in syntax.Elements)
                {
                    if (elementSyntax is RangeExpressionSyntax spreadSyntax && spreadSyntax.Right != null)
                    {
                        var spreadType = BindExpression(spreadSyntax.Right);
                        if (spreadType.Type is ArrayTypeSymbol at)
                        {
                            inferredElement ??= at.ElementType;
                        }
                    }
                    else
                    {
                        var elementType = BindExpression(elementSyntax).Type;
                        if (elementType != TypeSymbol.Error)
                        {
                            inferredElement ??= elementType;
                        }
                    }
                }
            }

            // 空集合 + 无目标类型 → 默认 int[]（i32[]）
            var element = inferredElement ?? TypeSymbol.Int32;
            var arrayType = TypeSymbol.ArrayOf(element);

            var initializers = ImmutableArray.CreateBuilder<BoundExpression>();
            var hasRuntimeSpread = false;
            foreach (var elementSyntax in syntax.Elements)
            {
                if (elementSyntax is RangeExpressionSyntax spreadSyntax && spreadSyntax.Right != null)
                {
                    var spread = BindExpression(spreadSyntax.Right);
                    if (spread.Type is not ArrayTypeSymbol spreadArray ||
                        spreadArray.ElementType != element)
                    {
                        _diagnostics.ReportError(spreadSyntax.Right.Location,
                            $"集合表达式 spread '..' 的操作数必须是 '{element}[]' 数组。");
                        continue;
                    }

                    if (spread is BoundArrayCreationExpression { Initializers.Length: > 0 } arrayLiteral)
                    {
                        // 编译期字面量数组：直接透传元素
                        foreach (var item in arrayLiteral.Initializers)
                        {
                            initializers.Add(item);
                        }
                    }
                    else
                    {
                        // 运行时 spread：NewArray element 标记，由发射端按运行时长拷贝（三后端）。
                        initializers.Add(new BoundArraySpreadExpression(spreadSyntax.Right, spread));
                        hasRuntimeSpread = true;
                    }
                }
                else
                {
                    initializers.Add(BindConversion(elementSyntax.Location, BindExpression(elementSyntax), element));
                }
            }

            BoundExpression length;
            if (hasRuntimeSpread)
            {
                // 运行时长度 = 各 spread.Length + 字面量元素数
                BoundExpression? sum = null;
                var literalCount = 0;
                foreach (var initializer in initializers)
                {
                    if (initializer is BoundArraySpreadExpression spreadExpr)
                    {
                        var spreadLength = BindArrayLengthOf(spreadExpr.Array);
                        sum = sum == null ? spreadLength : new BoundBinaryExpression(syntax, sum,
                            BoundBinaryOperator.Bind(CoreSyntax.SyntaxKind.PlusToken, sum.Type, spreadLength.Type)!,
                            spreadLength);
                    }
                    else
                    {
                        literalCount++;
                    }
                }

                if (sum == null)
                {
                    sum = new BoundLiteralExpression(syntax, 0);
                }

                if (literalCount > 0)
                {
                    sum = new BoundBinaryExpression(syntax, sum,
                        BoundBinaryOperator.Bind(CoreSyntax.SyntaxKind.PlusToken, sum.Type, TypeSymbol.Int32)!,
                        new BoundLiteralExpression(syntax, literalCount));
                }

                length = sum;
            }
            else
            {
                length = new BoundLiteralExpression(syntax, initializers.Count);
            }

            return new BoundArrayCreationExpression(syntax, arrayType, length, initializers.ToImmutable());
        }

        /// <summary>数组 Length 作为 Bound 表达式（`arr.Length`，运行时可求值；用于集合表达式运行时长度求和）。</summary>
        private BoundExpression BindArrayLengthOf(BoundExpression array)
        {
            return new BoundMemberAccessExpression(array.Syntax!, TypeSymbol.Int32, array, "Length", null);
        }

        private BoundExpression BindElementAccessExpression(ElementAccessExpressionSyntax syntax)
        {
            // ^n (index from end) → new Index(n, fromEnd: true)
            if (syntax.Index is UnaryExpressionSyntax unary && unary.OperatorToken.Kind == CoreSyntax.SyntaxKind.HatToken)
            {
                var boundTarget = BindExpression(syntax.Expression);
                if (boundTarget.Type == TypeSymbol.Error)
                    return new BoundErrorExpression(syntax);

                var boundOperand = BindExpression(unary.Operand);
                var indexType = LookupType("Index") as NamedTypeSymbol;
                if (indexType != null)
                {
                    var fromEndTrue = new BoundLiteralExpression(syntax.Index, true, TypeSymbol.Boolean);
                    var indexCtor = indexType.GetMethod("Index");
                    if (indexCtor != null)
                    {
                        var indexObj = new BoundObjectCreationExpression(syntax.Index, indexType,
                            ImmutableArray.Create<BoundExpression>(boundOperand, fromEndTrue), indexCtor);

                        // N1：降级为显式 GetOffset(length) 实例调用 + 普通 i32 元素访问——三后端零特判共享
                        //（facade 方法体为纯算术；IL 直连 BCL System.Index.GetOffset；native/解释器编译 .co 体）。
                        // target 经 Length 重复出现，与下方算术回退的既有求值语义一致。
                        var offsetCall = TryBindIndexOffset(syntax.Index, indexObj, boundTarget);
                        if (offsetCall != null)
                        {
                            var resolvedElementType = boundTarget.Type == TypeSymbol.String
                                ? TypeSymbol.Char
                                : boundTarget.Type.ElementType ?? TypeSymbol.Error;
                            return new BoundElementAccessExpression(syntax, resolvedElementType, boundTarget, offsetCall);
                        }

                        return new BoundElementAccessExpression(syntax, boundTarget.Type.ElementType ?? TypeSymbol.Error,
                            boundTarget, indexObj);
                    }
                }
                // Fallback: direct arithmetic
                if (boundTarget.Type.ElementType == null)
                {
                    _diagnostics.ReportIndexRequiresArray(syntax.Location, boundTarget.Type);
                    return new BoundErrorExpression(syntax);
                }
                var lengthExpr = new BoundMemberAccessExpression(syntax.Index, TypeSymbol.Int32, boundTarget, "Length");
                var boundIndex = BoundNodeFactory.Binary(syntax.Index, lengthExpr,
                    CoreSyntax.SyntaxKind.MinusToken, boundOperand);
                return new BoundElementAccessExpression(syntax, boundTarget.Type.ElementType, boundTarget, boundIndex);
            }

            // start..end / start.. / ..end / .. (range expression) → new Range(start, end)
            if (syntax.Index is RangeExpressionSyntax range)
            {
                return BindRangeExpression(syntax, range);
            }

            var boundTarget2 = BindExpression(syntax.Expression);
            var boundIndex2 = BindExpression(syntax.Index);

            if (boundTarget2.Type == TypeSymbol.Error)
            {
                return new BoundErrorExpression(syntax);
            }

            if (boundTarget2.Type == TypeSymbol.String)
            {
                // string[index] → char（下标须为 i32）
                if (boundIndex2.Type != TypeSymbol.Error && boundIndex2.Type != TypeSymbol.Int32)
                {
                    _diagnostics.ReportCannotConvert(syntax.Index.Location, boundIndex2.Type, TypeSymbol.Int32);
                    boundIndex2 = new BoundErrorExpression(syntax.Index);
                }

                return new BoundElementAccessExpression(syntax, TypeSymbol.Char, boundTarget2, boundIndex2);
            }

            // 索引器（this[...]）：重定向到 get_Item
            if (boundTarget2.Type is NamedTypeSymbol cls)
            {
                var indexer = cls.GetIndexer();
                if (indexer != null && indexer.Getter != null)
                {
                    var indexParameterType = indexer.Getter.Parameters[0].Type;
                    if (boundIndex2.Type != TypeSymbol.Error)
                    {
                        boundIndex2 = BindConversion(syntax.Index.Location, boundIndex2, indexParameterType);
                    }

                    var facade = cls.IsFacadeClass || (cls is InstantiatedTypeSymbol inst && inst.GenericDefinition?.IsFacadeClass == true);
                    if (facade)
                    {
                        return new BoundCallExpression(syntax, indexer.Getter, ImmutableArray.Create(boundTarget2, boundIndex2));
                    }

                    return new BoundMemberCallExpression(syntax, boundTarget2, "get_Item", ImmutableArray.Create(boundIndex2), indexer.Type, indexer.Getter);
                }
            }

            if (boundTarget2.Type.ElementType == null)
            {
                _diagnostics.ReportIndexRequiresArray(syntax.Location, boundTarget2.Type);
                return new BoundErrorExpression(syntax);
            }

            // N1：Index 类型索引变量（var i = ^1; arr[i]）→ GetOffset(length) 降级，与 ^ 字面量路径同构
            if (boundIndex2.Type is NamedTypeSymbol { IsFacadeClass: true } indexVariableType &&
                indexVariableType.FullName == "System.Index")
            {
                var offsetVariableCall = TryBindIndexOffset(syntax.Index, boundIndex2, boundTarget2);
                if (offsetVariableCall != null)
                {
                    return new BoundElementAccessExpression(syntax, boundTarget2.Type.ElementType, boundTarget2, offsetVariableCall);
                }
            }

            return new BoundElementAccessExpression(syntax, boundTarget2.Type.ElementType, boundTarget2, boundIndex2);
        }

        /// <summary>
        /// N1：Index 类型表达式 → GetOffset(length) 实例调用降级（i32）。
        /// 自型 facade struct（Index）保留实例方法形状（对齐 BCL System.Index.GetOffset），
        /// 调用形状 = BoundMemberCallExpression(receiver, method, args)。
        /// </summary>
        private BoundExpression? TryBindIndexOffset(CoreSyntax.SyntaxNode syntax, BoundExpression indexObj, BoundExpression target)
        {
            if (indexObj.Type is not NamedTypeSymbol indexType)
            {
                return null;
            }

            var getOffset = indexType.GetMethod("GetOffset");
            if (getOffset == null)
            {
                return null;
            }

            var lengthExpr = new BoundMemberAccessExpression(syntax, TypeSymbol.Int32, target, "Length");
            return new BoundMemberCallExpression(syntax, indexObj, "GetOffset",
                ImmutableArray.Create<BoundExpression>(lengthExpr), TypeSymbol.Int32, getOffset);
        }

        /// <summary>
        /// arr[start..end] → new Range(start, end)
        /// </summary>
        private BoundExpression BindRangeExpression(ElementAccessExpressionSyntax syntax, RangeExpressionSyntax range)
        {
            var boundTarget = BindExpression(syntax.Expression);
            if (boundTarget.Type == TypeSymbol.Error)
                return new BoundErrorExpression(syntax);

            if (boundTarget.Type.ElementType == null)
            {
                _diagnostics.ReportIndexRequiresArray(syntax.Location, boundTarget.Type);
                return new BoundErrorExpression(syntax);
            }

            var rangeType = LookupType("Range") as NamedTypeSymbol;
            var indexType = LookupType("Index") as NamedTypeSymbol;

            if (rangeType != null && indexType != null)
            {
                // Build start Index
                BoundExpression boundStartIndex;
                if (range.Left != null)
                {
                    var indexCtor = indexType.GetMethod("Index");
                    if (range.Left is UnaryExpressionSyntax leftUnary && leftUnary.OperatorToken.Kind == CoreSyntax.SyntaxKind.HatToken)
                    {
                        // ^n：先拦截再绑定（对 ^ 一元表达式调用 BindExpression 会因无对应一元运算符而崩溃）
                        var leftOperand = BindExpression(leftUnary.Operand);
                        var fromEndTrue = new BoundLiteralExpression(range.Left, true, TypeSymbol.Boolean);
                        if (indexCtor != null)
                            boundStartIndex = new BoundObjectCreationExpression(range.Left, indexType,
                                ImmutableArray.Create<BoundExpression>(leftOperand, fromEndTrue), indexCtor);
                        else
                            boundStartIndex = new BoundLiteralExpression(range.Left, 0, TypeSymbol.Int32);
                    }
                    else
                    {
                        var boundStartValue = BindExpression(range.Left);
                        var fromEndFalse = new BoundLiteralExpression(range.Left, false, TypeSymbol.Boolean);
                        if (indexCtor != null)
                            boundStartIndex = new BoundObjectCreationExpression(range.Left, indexType,
                                ImmutableArray.Create<BoundExpression>(boundStartValue, fromEndFalse), indexCtor);
                        else
                            boundStartIndex = boundStartValue;
                    }
                }
                else
                {
                    // ..b → Index.Start
                    var indexCtor = indexType.GetMethod("Index");
                    var zero = new BoundLiteralExpression(range, 0, TypeSymbol.Int32);
                    var fromEndFalse = new BoundLiteralExpression(range, false, TypeSymbol.Boolean);
                    if (indexCtor != null)
                        boundStartIndex = new BoundObjectCreationExpression(range, indexType,
                            ImmutableArray.Create<BoundExpression>(zero, fromEndFalse), indexCtor);
                    else
                        boundStartIndex = zero;
                }

                // Build end Index
                BoundExpression boundEndIndex;
                if (range.Right != null)
                {
                    var indexCtor = indexType.GetMethod("Index");
                    if (range.Right is UnaryExpressionSyntax rightUnary && rightUnary.OperatorToken.Kind == CoreSyntax.SyntaxKind.HatToken)
                    {
                        // ^n：先拦截再绑定（同上）
                        var rightOperand = BindExpression(rightUnary.Operand);
                        var fromEndTrue = new BoundLiteralExpression(range.Right, true, TypeSymbol.Boolean);
                        if (indexCtor != null)
                            boundEndIndex = new BoundObjectCreationExpression(range.Right, indexType,
                                ImmutableArray.Create<BoundExpression>(rightOperand, fromEndTrue), indexCtor);
                        else
                            boundEndIndex = new BoundMemberAccessExpression(range, TypeSymbol.Int32, boundTarget, "Length");
                    }
                    else
                    {
                        var boundEndValue = BindExpression(range.Right);
                        var fromEndFalse = new BoundLiteralExpression(range.Right, false, TypeSymbol.Boolean);
                        if (indexCtor != null)
                            boundEndIndex = new BoundObjectCreationExpression(range.Right, indexType,
                                ImmutableArray.Create<BoundExpression>(boundEndValue, fromEndFalse), indexCtor);
                        else
                            boundEndIndex = boundEndValue;
                    }
                }
                else
                {
                    // a.. → Index.End (IsFromEnd=true, Value=0)
                    var indexCtor = indexType.GetMethod("Index");
                    var zero = new BoundLiteralExpression(range, 0, TypeSymbol.Int32);
                    var fromEndTrue = new BoundLiteralExpression(range, true, TypeSymbol.Boolean);
                    if (indexCtor != null)
                        boundEndIndex = new BoundObjectCreationExpression(range, indexType,
                            ImmutableArray.Create<BoundExpression>(zero, fromEndTrue), indexCtor);
                    else
                        boundEndIndex = new BoundMemberAccessExpression(range, TypeSymbol.Int32, boundTarget, "Length");
                }

                // Build Range object
                var rangeCtor = rangeType.GetMethod("Range");
                if (rangeCtor != null)
                {
                    var rangeObj = new BoundObjectCreationExpression(syntax, rangeType,
                        ImmutableArray.Create(boundStartIndex, boundEndIndex), rangeCtor);

                    // N1：降级为 Start/End + GetOffset(length) 组合 + CopyRange(target, start, count)——
                    // 三后端零特判共享。不走 GetOffsetAndLength（BCL 返回 ValueTuple，IL 元数据读侧
                    // 解析 GENERICINST 签名受限）；Start/End/GetOffset 均为非元组返回，三路直连。
                    var getStart = rangeType.GetMethod("get_Start");
                    var getEnd = rangeType.GetMethod("get_End");
                    if (getStart != null && getEnd != null)
                    {
                        var rangeLengthExpr = new BoundMemberAccessExpression(syntax, TypeSymbol.Int32, boundTarget, "Length");

                        var startObj = new BoundMemberCallExpression(syntax, rangeObj, "get_Start",
                            ImmutableArray<BoundExpression>.Empty, indexType, getStart);
                        var endObj = new BoundMemberCallExpression(syntax, rangeObj, "get_End",
                            ImmutableArray<BoundExpression>.Empty, indexType, getEnd);

                        var startOffset = TryBindIndexOffset(syntax, startObj, boundTarget);
                        var endOffset = TryBindIndexOffset(syntax, endObj, boundTarget);
                        if (startOffset != null && endOffset != null)
                        {
                            var sliceCount = BoundNodeFactory.Binary(syntax, endOffset, CoreSyntax.SyntaxKind.MinusToken, startOffset);
                            return new BoundCallExpression(syntax, GetCopyRangeMethod(syntax, boundTarget.Type.ElementType),
                                ImmutableArray.Create<BoundExpression>(boundTarget, startOffset, sliceCount));
                        }
                    }

                    return new BoundElementAccessExpression(syntax, boundTarget.Type.ElementType,
                        boundTarget, rangeObj);
                }
            }

            // Fallback: direct arithmetic (CopyRange)
            var elementType = boundTarget.Type.ElementType;
            var lengthExpr = new BoundMemberAccessExpression(range, TypeSymbol.Int32, boundTarget, "Length");

            BoundExpression boundStart;
            if (range.Left is UnaryExpressionSyntax leftUnary2 && leftUnary2.OperatorToken.Kind == CoreSyntax.SyntaxKind.HatToken)
            {
                // ^n：先拦截再绑定（对 ^ 一元表达式调用 BindExpression 会因无对应一元运算符而崩溃）
                var leftOperand = BindExpression(leftUnary2.Operand);
                boundStart = BoundNodeFactory.Binary(range.Left, lengthExpr, CoreSyntax.SyntaxKind.MinusToken, leftOperand);
            }
            else
            {
                boundStart = range.Left != null
                    ? BindExpression(range.Left)
                    : new BoundLiteralExpression(range, 0, TypeSymbol.Int32);
            }

            BoundExpression boundEnd;
            if (range.Right is UnaryExpressionSyntax rightUnary2 && rightUnary2.OperatorToken.Kind == CoreSyntax.SyntaxKind.HatToken)
            {
                var rightOperand = BindExpression(rightUnary2.Operand);
                boundEnd = BoundNodeFactory.Binary(range.Right, lengthExpr, CoreSyntax.SyntaxKind.MinusToken, rightOperand);
            }
            else
            {
                boundEnd = range.Right != null
                    ? BindExpression(range.Right)
                    : lengthExpr;
            }

            var count = BoundNodeFactory.Binary(range, boundEnd, CoreSyntax.SyntaxKind.MinusToken, boundStart);
            return new BoundCallExpression(syntax, GetCopyRangeMethod(syntax, elementType),
                ImmutableArray.Create(boundTarget, boundStart, count));
        }

        private FunctionSymbol GetCopyRangeMethod(CoreSyntax.SyntaxNode syntax, TypeSymbol elementType)
        {
            // Use a synthetic method: static T[] CopyRange(T[] source, int start, int count)
            var arrayType = TypeSymbol.ArrayOf(elementType);
            var sourceParam = new ParameterSymbol("source", arrayType, 0);
            var startParam = new ParameterSymbol("start", TypeSymbol.Int32, 1);
            var countParam = new ParameterSymbol("count", TypeSymbol.Int32, 2);
            var parameters = ImmutableArray.Create(sourceParam, startParam, countParam);
            return new FunctionSymbol("CopyRange", parameters, arrayType, null, builtinKind: BuiltinKind.CopyRange);
        }

        private BoundExpression BindMemberAccessExpression(MemberAccessExpressionSyntax syntax)
        {
            var identifier = syntax.IdentifierToken.Text;

            // 静态字段访问：MathHelpers.Count / My.App.Utils.Count
            if (ResolveDottedTypeName(syntax.Expression) is string staticTypeName &&
                LookupType(staticTypeName) is NamedTypeSymbol staticType &&
                staticType.GetField(identifier) is FieldSymbol staticField &&
                staticField.IsStatic)
            {
                if (!IsAccessibleMember(staticField.Visibility, staticField.ContainingClass))
                {
                    _diagnostics.ReportCannotAccessMember(syntax.IdentifierToken.Location, identifier, staticField.Visibility);
                    return new BoundErrorExpression(syntax);
                }

                return new BoundMemberAccessExpression(syntax, staticField.Type, new BoundStaticTypeExpression(syntax.Expression, staticType), identifier, staticField);
            }

            // 枚举成员访问（Color.Red / My.App.Color.Red）：左侧为枚举类型名 → 折叠为常量字面量
            if (ResolveDottedTypeName(syntax.Expression) is string enumTypeName &&
                LookupType(enumTypeName) is NamedTypeSymbol { TypeKind: TypeKind.Enum } enumType)
            {
                if (enumType.TryGetMember(syntax.IdentifierToken.Text, out var value))
                {
                    return new BoundLiteralExpression(syntax, value, enumType);
                }

                _diagnostics.ReportEnumMemberNotDefined(syntax.IdentifierToken.Location, enumType.Name, syntax.IdentifierToken.Text);
                return new BoundErrorExpression(syntax);
            }

            // 6e-M19 M2-b：facade 静态常量（i32.MaxValue / Double.NaN 等）——左侧为基元类型名，折叠为字面量
            if (ResolveDottedTypeName(syntax.Expression) is string facadeConstTypeName &&
                LookupType(facadeConstTypeName) is TypeSymbol constReceiverType &&
                FacadeNameOfType(constReceiverType) is string constFacadeName &&
                FacadeConstants.TryGetValue(constFacadeName, out var constTable) &&
                constTable.TryGetValue(identifier, out var constantValue))
            {
                return new BoundLiteralExpression(syntax, constantValue);
            }

            var boundTarget = BindExpression(syntax.Expression);

            if (boundTarget.Type == TypeSymbol.Error)
            {
                return new BoundErrorExpression(syntax);
            }

            // 类字段访问：point._x
            if (boundTarget.Type is NamedTypeSymbol classType && classType != TypeSymbol.String && !classType.IsPrimitiveValueType)
            {
                var field = classType.GetField(identifier);
                if (field != null)
                {
                    if (!IsAccessibleMember(field.Visibility, field.ContainingClass))
                    {
                        _diagnostics.ReportCannotAccessMember(syntax.IdentifierToken.Location, identifier, field.Visibility);
                        return new BoundErrorExpression(syntax);
                    }

                    return new BoundMemberAccessExpression(syntax, field.Type, boundTarget, identifier, field);
                }

                // 6e-M22 C5+ 多播：事件不能作为值读取（CS0070 对齐）——仅允许语句级 +=/-= 与类内裸名触发。
                if (classType.GetEvent(identifier) is EventSymbol)
                {
                    _diagnostics.ReportEventNotAValue(syntax.IdentifierToken.Location, identifier);
                    return new BoundErrorExpression(syntax);
                }

                // 属性读：obj.Name → get_Name()
                var property = classType.GetProperty(identifier);
                if (property != null && property.Getter != null)
                {
                    if (!IsAccessibleMember(property.Getter.Visibility, property.Getter.ContainingClass!))
                    {
                        _diagnostics.ReportCannotAccessMember(syntax.IdentifierToken.Location, identifier, property.Getter.Visibility);
                        return new BoundErrorExpression(syntax);
                    }

                    var facadeStaticContainerLike = !classType.IsInterface && (classType.FacadeThisType != null ||
                                       (classType.IsValueType == false && !classType.Fields.Any(f => !f.IsStatic)));
                    if (classType.IsFacadeClass && facadeStaticContainerLike)
                    {
                        // 基元别名 facade：getter 已静态降级 + 显式 this 首参
                        var thisArg = BindConversion(syntax.IdentifierToken.Location, boundTarget, property.Getter.Parameters[0].Type);
                        return new BoundCallExpression(syntax, property.Getter, ImmutableArray.Create(thisArg));
                    }

                    return new BoundMemberCallExpression(syntax, boundTarget, property.Getter.Name, ImmutableArray<BoundExpression>.Empty, property.Type, property.Getter);
                }

                _diagnostics.ReportUnknownMember(syntax.IdentifierToken.Location, identifier, boundTarget.Type);
                return new BoundErrorExpression(syntax);
            }

            // 本轮仅支持数组/字符串的 Length（int 只读）；record/字符串成员访问后续里程碑
            if (boundTarget.Type.ElementType != null && identifier == "Length")
            {
                return new BoundMemberAccessExpression(syntax, TypeSymbol.Int32, boundTarget, identifier);
            }

            if (boundTarget.Type == TypeSymbol.String && identifier == "Length")
            {
                return new BoundMemberAccessExpression(syntax, TypeSymbol.Int32, boundTarget, identifier);
            }

            _diagnostics.ReportUnknownMember(syntax.IdentifierToken.Location, identifier, boundTarget.Type);
            return new BoundErrorExpression(syntax);
        }

        private BoundExpression BindMemberCallExpression(MemberCallExpressionSyntax syntax)
        {
            var identifier = syntax.IdentifierToken.Text;

            // 泛型显式实参（6e-M22 C1）：成员/类静态/命名空间限定三路实例化调用
            if (syntax.TypeArguments != null)
            {
                return BindGenericMemberMethodCall(syntax);
            }

            // 命名空间限定函数调用：System.Math.Max(...) / using System; + Math.Max(...)
            // 先于类静态方法路径（避免 System.Math.Max 被 .NET 真实类型劫持）
            if (TryBindNamespaceFunctionCall(syntax, identifier, out var namespaceCall))
            {
                return namespaceCall;
            }

            // 静态方法调用：MathHelpers.Square(2) / My.App.Utils.Square(2) / System.Math.Max(3,5)（target 是类型名，可为点号全名/别名）
            // 6e-M18：按参数类型解析重载（GetMethods 取全部同名静态方法）。
            if (ResolveDottedTypeName(syntax.Expression) is string staticTypeName &&
                LookupType(staticTypeName) is NamedTypeSymbol staticType)
            {
                var staticCandidates = staticType.GetMethods(identifier)
                    .Where(m => m.IsStatic && IsAccessibleMember(m.Visibility, staticType))
                    .ToImmutableArray();

                if (!staticCandidates.IsEmpty)
                {
                    var staticArguments = ImmutableArray.CreateBuilder<BoundExpression>();
                    foreach (var argument in syntax.Arguments)
                    {
                        staticArguments.Add(BindExpression(argument));
                    }

                    var staticMethod = ResolveMemberOverload(syntax.IdentifierToken.Location, identifier, staticCandidates, staticArguments.ToImmutable());
                    if (staticMethod == null)
                    {
                        return new BoundErrorExpression(syntax);
                    }

                    var arguments = ReorderCallArguments(syntax, syntax.Arguments, staticArguments.ToImmutable(), staticMethod.Parameters, BindArgumentConversion);

                    ReportObsoleteUsage(syntax.IdentifierToken.Location, staticMethod);
                    return new BoundMemberCallExpression(syntax, new BoundStaticTypeExpression(syntax.Expression, staticType), identifier, arguments, staticMethod.ReturnType, staticMethod);
                }
            }

            var boundExpression = BindExpression(syntax.Expression);

            if (boundExpression.Type == TypeSymbol.Error)
            {
                return new BoundErrorExpression(syntax);
            }

            var boundArguments = ImmutableArray.CreateBuilder<BoundExpression>();
            foreach (var argument in syntax.Arguments)
            {
                boundArguments.Add(BindExpression(argument));
            }

            if (boundExpression.Type is NamedTypeSymbol classType && classType != TypeSymbol.String && !classType.IsPrimitiveValueType)
            {
                var facadeStaticContainerLike = !classType.IsInterface && (classType.FacadeThisType != null ||
                                       (classType.IsValueType == false && !classType.Fields.Any(f => !f.IsStatic)));
                    if (classType.IsFacadeClass && facadeStaticContainerLike)
                {
                    var facadeMemberCall = TryBindFacadeMemberCall(syntax, identifier, boundExpression, boundArguments.ToImmutable());
                    if (facadeMemberCall != null) return facadeMemberCall;
                    var facadeObjectFace = TryBindObjectFaceMemberCall(syntax, identifier, boundExpression, boundArguments.ToImmutable());
                    if (facadeObjectFace != null) return facadeObjectFace;
                    _diagnostics.ReportUnknownMember(syntax.IdentifierToken.Location, identifier, boundExpression.Type);
                    return new BoundErrorExpression(syntax);
                }

                var instanceMethods = ImmutableArray.CreateBuilder<FunctionSymbol>();
                foreach (var candidateMethod in classType.GetMethods(identifier))
                {
                    if (candidateMethod.IsStatic || candidateMethod.IsConstructor)
                    {
                        continue;
                    }

                    // 继承链由派生到基类遍历：同签名只保留最派生实现（override 不构成重载歧义）。
                    var overridden = false;
                    foreach (var kept in instanceMethods)
                    {
                        if (SameMethodSignature(kept, candidateMethod))
                        {
                            overridden = true;
                            break;
                        }
                    }

                    if (!overridden)
                    {
                        instanceMethods.Add(candidateMethod);
                    }
                }

                if (instanceMethods.Count > 0)
                {
                    var method = ResolveMemberOverload(syntax.IdentifierToken.Location, identifier, instanceMethods.ToImmutable(), boundArguments.ToImmutable());
                    if (method == null)
                    {
                        return new BoundErrorExpression(syntax);
                    }

                    if (!IsAccessibleMember(method.Visibility, method.ContainingClass!))
                    {
                        _diagnostics.ReportCannotAccessMember(syntax.IdentifierToken.Location, identifier, method.Visibility);
                        return new BoundErrorExpression(syntax);
                    }

                    var isBase = boundExpression is BoundBaseExpression;

                    var arguments = ImmutableArray.CreateBuilder<BoundExpression>();
                    // 走 BindArgumentConversion（而非裸 BindConversion）：成员调用此前绕过了
                    // byref 形参对应校验与 out var 内联声明，params 展开也只在此路径实现
                    foreach (var reorderedArgument in ReorderCallArguments(syntax, syntax.Arguments, boundArguments.ToImmutable(), method.Parameters, BindArgumentConversion))
                    {
                        arguments.Add(reorderedArgument);
                    }

                    ReportObsoleteUsage(syntax.IdentifierToken.Location, method);
                    return new BoundMemberCallExpression(syntax, boundExpression, identifier, arguments.ToImmutable(), method.ReturnType, method, isBase);
                }

                // 6e-M22 C5+ 多播：事件不可作为值调用（CS0070 对齐）——触发仅限声明类内裸名。
                if (classType.GetEvent(identifier) is EventSymbol)
                {
                    _diagnostics.ReportEventNotAValue(syntax.IdentifierToken.Location, identifier);
                    return new BoundErrorExpression(syntax);
                }

                // 函数值字段间接调用（6e-M22 C4）：`obj.handler(x)` —— 实例字段持有函数值
                var functionField = classType.GetField(identifier);
                if (functionField?.Type is FunctionTypeSymbol fieldFunction)
                {
                    if (!IsAccessibleMember(functionField.Visibility, classType))
                    {
                        _diagnostics.ReportCannotAccessMember(syntax.IdentifierToken.Location, identifier, functionField.Visibility);
                        return new BoundErrorExpression(syntax);
                    }

                    var fieldCallee = new BoundMemberAccessExpression(syntax.Expression, functionField.Type, boundExpression, identifier, functionField);
                    return BindFunctionValueInvocation(syntax.IdentifierToken.Location, identifier, syntax.Arguments, fieldCallee, fieldFunction);
                }

                // 阶段 4：扩展方法回退——成员未找到时查 this 修饰首参匹配的静态方法
                var extCall = TryBindExtensionMethodCall(syntax, boundExpression, identifier, boundArguments.ToImmutable());
                if (extCall != null) return extCall;

                _diagnostics.ReportUnknownMember(syntax.IdentifierToken.Location, identifier, boundExpression.Type);
                return new BoundErrorExpression(syntax);
            }

            if (boundExpression.Type == TypeSymbol.String && identifier == "substring")
            {
                if (syntax.Arguments.Count != 2)
                {
                    _diagnostics.ReportWrongArgumentCount(syntax.IdentifierToken.Location, identifier, 2, syntax.Arguments.Count);
                    return new BoundErrorExpression(syntax);
                }

                var arguments = ImmutableArray.CreateBuilder<BoundExpression>();
                for (var i = 0; i < 2; i++)
                {
                    arguments.Add(BindConversion(syntax.Arguments[i].Location, boundArguments[i], TypeSymbol.Int32));
                }

                return new BoundMemberCallExpression(syntax, boundExpression, identifier, arguments.ToImmutable(), TypeSymbol.String);
            }

            // 6e-M19 M2-b：facade 路由——基元/string receiver 的实例调用绑定到 facade 类（声明侧已降级静态）
            var demoted = TryBindFacadeMemberCall(syntax, identifier, boundExpression, boundArguments.ToImmutable());
            if (demoted != null)
            {
                return demoted;
            }

            // 6e-M19 M2-c：Object 成员面回退——基元/string/any receiver 的 Object 方法
            // （ToString/GetHashCode/Equals/GetType；facade 同名方法优先，未命中才落到这里）
            var objectFace = TryBindObjectFaceMemberCall(syntax, identifier, boundExpression, boundArguments.ToImmutable());
            if (objectFace != null)
            {
                return objectFace;
            }

            _diagnostics.ReportUnknownMember(syntax.IdentifierToken.Location, identifier, boundExpression.Type);
            return new BoundErrorExpression(syntax);
        }

        /// <summary>
        /// 6e-M19 M2-c：Object 成员面回退绑定。receiver 非 NamedTypeSymbol（基元/string/any）时查
        /// SystemObject 单例的实例方法（虚四方法），receiver 保持表达式形状（三后端按 BuiltinKind 分发，
        /// 值类型装箱由发射器处理）。用户类 receiver 走上方 GetMethod 沿链路径，不经此处。
        /// </summary>
        private BoundExpression? TryBindObjectFaceMemberCall(
            MemberCallExpressionSyntax syntax,
            string identifier,
            BoundExpression receiver,
            ImmutableArray<BoundExpression> arguments)
        {
            if (receiver.Type == TypeSymbol.Void || receiver.Type == TypeSymbol.Error)
            {
                return null;
            }

            var candidates = NamedTypeSymbol.SystemObject.GetMethods(identifier)
                .Where(m => !m.IsStatic && m.BuiltinKind != null && IsAccessibleMember(m.Visibility, NamedTypeSymbol.SystemObject))
                .ToImmutableArray();
            if (candidates.IsEmpty)
            {
                return null;
            }

            var method = ResolveMemberOverload(syntax.IdentifierToken.Location, identifier, candidates, arguments);
            if (method == null)
            {
                return new BoundErrorExpression(syntax);
            }

            if (!ArgumentCountFits(method.Parameters, syntax.Arguments.Count))
            {
                _diagnostics.ReportWrongArgumentCount(syntax.IdentifierToken.Location, identifier, MinArgumentCount(method.Parameters), syntax.Arguments.Count);
                return new BoundErrorExpression(syntax);
            }

            var converted = ImmutableArray.CreateBuilder<BoundExpression>(method.Parameters.Length);
            foreach (var reorderedArgument in ReorderCallArguments(syntax, syntax.Arguments, arguments, method.Parameters, (loc, val, p) =>
            {
                // 参数类型 any：非 void 值隐式装箱/引用转换（Conversion.Classify）；byref 走统一校验
                return BindArgumentConversion(loc, val, p);
            }))
            {
                converted.Add(reorderedArgument);
            }

            return new BoundMemberCallExpression(syntax, receiver, identifier, converted.ToImmutable(), method.ReturnType, method);
        }

        /// <summary>
        /// 6e-M19 M2-b：facade 成员路由。receiver 为基元/string 时查找对应 facade 类（System.Int32 等，
        /// stdlib coa 注入）的方法（声明侧已降级为静态、首参 this），receiver 前置为首参完成静态容器
        /// 调用绑定，三后端零特判发射。未命中返回 null（外层继续报 UnknownMember）。
        /// </summary>
        private BoundExpression? TryBindFacadeMemberCall(
            MemberCallExpressionSyntax syntax,
            string identifier,
            BoundExpression receiver,
            ImmutableArray<BoundExpression> arguments)
        {
            var facadeClass = ResolveFacadeClass(receiver.Type);
            if (facadeClass == null)
            {
                return null;
            }

            var candidates = facadeClass.GetMethods(identifier)
                .Where(m => m.IsStatic && !m.IsConstructor && IsAccessibleMember(m.Visibility, facadeClass))
                .ToImmutableArray();
            if (candidates.IsEmpty)
            {
                return null;
            }

            var demotedArguments = ImmutableArray.CreateBuilder<BoundExpression>(arguments.Length + 1);
            demotedArguments.Add(receiver);
            foreach (var argument in arguments)
            {
                demotedArguments.Add(argument);
            }

            var method = ResolveMemberOverload(syntax.IdentifierToken.Location, identifier, candidates, demotedArguments.ToImmutable());
            if (method == null)
            {
                return new BoundErrorExpression(syntax);
            }

            var boundArguments = ImmutableArray.CreateBuilder<BoundExpression>(method.Parameters.Length);
            boundArguments.Add(BindConversion(syntax.Expression.Location, receiver, method.Parameters[0].Type));
            for (var i = 0; i < arguments.Length; i++)
            {
                boundArguments.Add(BindConversion(syntax.Arguments[i].Location, arguments[i], method.Parameters[i + 1].Type));
            }

            // 6e-M19 M2-b：走 BoundCallExpression（顶层静态调用形状）——与 .coa 库函数消费同路径，
            // 规避 MemberCall 静态分支对含类归属符号的发射差异
            return new BoundCallExpression(syntax, method, boundArguments.ToImmutable());
        }

        /// <summary>receiver 类型 → facade 类（stdlib coa 注入；全名解析优先，coa 库直查兜底）。</summary>
        private NamedTypeSymbol? ResolveFacadeClass(TypeSymbol receiverType)
        {
            var fullName = FacadeNameOfType(receiverType);
            if (fullName == null)
            {
                return null;
            }

            // facade 类型自身（含 facade struct：其 FullName 即 BCL 全名、不在 FacadeTargets 中）
            // 直接返回自身，使其实例成员经 TryBindFacadeMemberCall 重定向到 BCL。
            if (receiverType is NamedTypeSymbol { IsFacadeClass: true } nts)
            {
                return nts;
            }

            // 全名映射表为准（coa 注入类不带序列化标记；声明侧/注入侧均已补齐，此处双保险）
            if (!FacadeTargets.ContainsKey(fullName))
            {
                return null;
            }

            if (LookupType(fullName) is NamedTypeSymbol viaLookup)
            {
                return viaLookup;
            }

            foreach (var library in _coaLibraries)
            {
                foreach (var candidate in library.Classes)
                {
                    if (candidate.FullName == fullName)
                    {
                        return candidate;
                    }
                }
            }

            return null;
        }

        /// <summary>命名空间限定函数调用解析：`System.Math.Max(...)`（精确前缀）或 `using System;` + `Math.Max(...)`（using 前缀）。</summary>
        private bool TryBindNamespaceFunctionCall(MemberCallExpressionSyntax syntax, string identifier, out BoundExpression result)
        {
            result = null!;

            if (!(ResolveDottedTypeName(syntax.Expression) is string prefix) || prefix.Length == 0)
            {
                return false;
            }

            var candidates = ResolveDottedFunctionCandidates(prefix, identifier);

            if (candidates == null)
            {
                return false;
            }

            var boundArguments = ImmutableArray.CreateBuilder<BoundExpression>();
            foreach (var argument in syntax.Arguments)
            {
                boundArguments.Add(BindExpression(argument));
            }

            var function = ResolveMemberOverload(syntax.IdentifierToken.Location, identifier, candidates.Value, boundArguments.ToImmutable());
            if (function == null)
            {
                result = new BoundErrorExpression(syntax);
                return true;
            }

            var reorderedArguments = ReorderCallArguments(syntax, syntax.Arguments, boundArguments.ToImmutable(), function.Parameters, BindArgumentConversion);
            result = new BoundCallExpression(syntax, function, reorderedArguments);
            return true;
        }

        /// <summary>
        /// 点号前缀 → 函数候选解析（6e-M22 C1 自 TryBindNamespaceFunctionCall 抽取共用）：
        /// using 别名目标（类静态/命名空间函数）→ 直接命名空间 → using 命名空间扩展。null = 前缀非函数形态。
        /// </summary>
        private ImmutableArray<FunctionSymbol>? ResolveDottedFunctionCandidates(string prefix, string identifier)
        {
            ImmutableArray<FunctionSymbol>? candidates;

            // 别名前缀（6e-M18）：`using Con = System.Console;` + `Con.WriteLine(...)` → 类静态方法 / 命名空间函数
            if (_usingAliases.TryGetValue(prefix, out var aliasTarget))
            {
                candidates = LookupUsingStaticMethods(aliasTarget, identifier)
                             ?? _scope.TryLookupNamespaceFunctions(aliasTarget, identifier);
            }
            else
            {
                candidates = _scope.TryLookupNamespaceFunctions(prefix, identifier);
            }

            if (candidates == null)
            {
                foreach (var ns in _usingNamespaces)
                {
                    var full = ns.Length == 0 ? prefix : ns + "." + prefix;
                    var usingCandidates = _scope.TryLookupNamespaceFunctions(full, identifier);
                    if (usingCandidates != null)
                    {
                        candidates = usingCandidates;
                        break;
                    }
                }
            }

            return candidates;
        }

        /// <summary>`using static <类>`：取目标类的静态方法候选（含访问性；目标非类返回 null）。</summary>
        private ImmutableArray<FunctionSymbol>? LookupUsingStaticMethods(string target, string identifier)
        {
            if (LookupType(target) is not NamedTypeSymbol cls)
            {
                return null;
            }

            var methods = cls.Methods
                .Where(m => m.Name == identifier && m.IsStatic && IsAccessibleMember(m.Visibility, cls))
                .ToImmutableArray();

            return methods.Length == 0 ? null : methods;
        }

        private BoundExpression BindUnaryExpression(UnaryExpressionSyntax syntax)
        {
            if (syntax.OperatorToken.Kind == CoreSyntax.SyntaxKind.PlusPlusToken ||
                syntax.OperatorToken.Kind == CoreSyntax.SyntaxKind.MinusMinusToken)
            {
                return BindIncrementOrDecrement(syntax, syntax.Operand, syntax.OperatorToken);
            }

            var boundOperand = BindExpression(syntax.Operand);

            if (boundOperand.Type == TypeSymbol.Error)
            {
                return new BoundErrorExpression(syntax);
            }

            var boundOperator = BoundUnaryOperator.Bind(syntax.OperatorToken.Kind, boundOperand.Type);

            if (boundOperator == null)
            {
                // 内建表未命中 → 回落用户定义一元运算符（`function operator -` / `operator !` / `operator ~`）
                var declaredKind = OperatorNames.UnaryFromToken(syntax.OperatorToken.Kind);
                if (declaredKind.HasValue)
                {
                    var method = _operators.ResolveUnary(declaredKind.Value, boundOperand.Type);
                    if (method != null)
                    {
                        var resultType = OperatorNames.IsComparison(declaredKind.Value)
                            ? TypeSymbol.Boolean
                            : method.ReturnType;

                        var op = BoundUnaryOperator.ForUserDefined(
                            BoundUnaryOperator.Translate(syntax.OperatorToken.Kind),
                            boundOperand.Type,
                            resultType,
                            method);

                        return new BoundUnaryExpression(syntax, op, boundOperand);
                    }
                }

                _diagnostics.ReportUndefinedUnaryOperator(syntax.OperatorToken.Location, syntax.OperatorToken.Text, boundOperand.Type);
                return new BoundErrorExpression(syntax);
            }

            return new BoundUnaryExpression(syntax, boundOperator, boundOperand);
        }

        private BoundExpression BindBinaryExpression(BinaryExpressionSyntax syntax)
        {
            var boundLeft = BindExpression(syntax.Left);
            var boundRight = BindExpression(syntax.Right);
            var operatorKind = syntax.OperatorToken.Kind;
            var boundOperator = BoundBinaryOperator.Bind(operatorKind, boundLeft.Type, boundRight.Type);

            if (boundOperator == null && boundLeft.Type != TypeSymbol.Error && boundRight.Type != TypeSymbol.Error &&
                (IsNumeric(boundLeft.Type) && IsNumeric(boundRight.Type) ||
                 IsNativeInt(boundLeft.Type) || IsNativeInt(boundRight.Type)))
            {
                // 6e-M21 Phase 1：二元数值提升——先求公共计算类型，两侧隐式归一后再查表
                var commonType = GetBinaryNumericResultType(boundLeft.Type, boundRight.Type, operatorKind);
                if (commonType != null)
                {
                    // 两侧统一归一到公共计算类型（移位计数同样提升，与各后端既有移位语义一致）
                    boundLeft = BindConversion(boundLeft.Syntax.Location, boundLeft, commonType, allowExplicit: false);
                    boundRight = BindConversion(boundRight.Syntax.Location, boundRight, commonType, allowExplicit: false);

                    boundOperator = BoundBinaryOperator.Bind(operatorKind, boundLeft.Type, boundRight.Type);
                }
            }

            // A-1 object 装箱提升（C# 语义）：`object v; v == 9` / `obj ?? x`——operatorKind 为
            // 相等/不等/空合并，且一侧为 object 另一侧可隐式装箱到 object 时，先把该侧装箱，
            // 再按 (object, object) 查表（BuiltInOperators 已注册；发射走既有装箱值比较/?? 脱糖路径）。
            if (boundOperator == null && boundLeft.Type != TypeSymbol.Error && boundRight.Type != TypeSymbol.Error)
            {
                var semanticKind = BoundBinaryOperator.Translate(operatorKind);
                if (semanticKind is BoundBinaryOperatorKind.Equals
                    or BoundBinaryOperatorKind.NotEquals
                    or BoundBinaryOperatorKind.NullCoalescing)
                {
                    if (boundLeft.Type == TypeSymbol.Object && boundRight.Type != TypeSymbol.Object)
                    {
                        var boxedRight = BindConversion(boundRight.Syntax.Location, boundRight, TypeSymbol.Object);
                        var promoted = BoundBinaryOperator.Bind(operatorKind, TypeSymbol.Object, boxedRight.Type);
                        if (promoted != null)
                        {
                            boundRight = boxedRight;
                            boundOperator = promoted;
                        }
                    }
                    else if (boundRight.Type == TypeSymbol.Object && boundLeft.Type != TypeSymbol.Object)
                    {
                        var boxedLeft = BindConversion(boundLeft.Syntax.Location, boundLeft, TypeSymbol.Object);
                        var promoted = BoundBinaryOperator.Bind(operatorKind, boxedLeft.Type, TypeSymbol.Object);
                        if (promoted != null)
                        {
                            boundLeft = boxedLeft;
                            boundOperator = promoted;
                        }
                    }
                }
            }

            if (boundLeft.Type == TypeSymbol.Error || boundRight.Type == TypeSymbol.Error)
            {
                return new BoundErrorExpression(syntax);
            }

            // 类类型 ==/!= 的内建结果是**合成的引用相等**（BoundBinaryOperator 的类/委托/null 分支）。
            // C# 规则：用户定义的 op_Equality/op_Inequality 优先于预定义引用相等——此处让用户定义先行。
            if (boundOperator != null &&
                (boundOperator.Kind == BoundBinaryOperatorKind.ReferenceEquals ||
                 boundOperator.Kind == BoundBinaryOperatorKind.ReferenceNotEquals))
            {
                if (TryBindUserDefinedBinaryOperator(syntax, boundLeft, boundRight, out var userDefinedComparison))
                {
                    return userDefinedComparison!;
                }
            }

            if (boundOperator == null)
            {
                // 内建表未命中 → 回落用户定义运算符重载（`function operator +`）
                if (TryBindUserDefinedBinaryOperator(syntax, boundLeft, boundRight, out var userDefined))
                {
                    return userDefined!;
                }

                _diagnostics.ReportUndefinedBinaryOperator(syntax.OperatorToken.Location, syntax.OperatorToken.Text, boundLeft.Type, boundRight.Type);
                return new BoundErrorExpression(syntax);
            }

            return new BoundBinaryExpression(syntax, boundLeft, boundOperator, boundRight);
        }

        /// <summary>
        /// 用户定义二元运算符回落：内建运算符表未命中时查 <see cref="Operators"/>。
        /// 比较/相等类结果恒为 bool，其余取运算符方法返回类型。
        /// </summary>
        private bool TryBindUserDefinedBinaryOperator(
            BinaryExpressionSyntax syntax,
            BoundExpression left,
            BoundExpression right,
            out BoundExpression? result)
        {
            result = null;

            var declaredKind = OperatorNames.FromToken(syntax.OperatorToken.Kind);
            if (!declaredKind.HasValue)
            {
                return false;
            }

            var method = _operators.ResolveBinary(declaredKind.Value, left.Type, right.Type);
            if (method == null)
            {
                return false;
            }

            var resultType = OperatorNames.IsComparison(declaredKind.Value)
                ? TypeSymbol.Boolean
                : method.ReturnType;

            var op = BoundBinaryOperator.ForUserDefined(
                BoundBinaryOperator.Translate(syntax.OperatorToken.Kind),
                left.Type,
                right.Type,
                resultType,
                method);

            result = new BoundBinaryExpression(syntax, left, op, right);
            return true;
        }

        /// <summary>
        /// 复合赋值脱糖的用户定义二元回落（C# §12.21.2：`x += y` 无显式复合赋值运算符时按 `x = x op y`
        /// 脱糖）：查 <see cref="OperatorRegistry"/> 的对应 `op_+`/`op_-` 且接收者类型作左操作数。
        /// 命中构造 <c>x op y</c>（用户定义）供外层套赋值；未命中返回 null（由调用方报未定义运算符）。
        /// </summary>
        private BoundExpression? TryBindUserDefinedCompoundFallback(
            CoreSyntax.SyntaxKind equivalentOperatorTokenKind,
            BoundExpression left,
            BoundExpression right)
        {
            if (left.Type == TypeSymbol.Error || right.Type == TypeSymbol.Error)
            {
                return null;
            }

            var declaredKind = OperatorNames.FromToken(equivalentOperatorTokenKind);
            if (!declaredKind.HasValue)
            {
                return null;
            }

            var method = _operators.ResolveBinary(declaredKind.Value, left.Type, right.Type);
            if (method == null)
            {
                return null;
            }

            var resultType = OperatorNames.IsComparison(declaredKind.Value)
                ? TypeSymbol.Boolean
                : method.ReturnType;

            var op = BoundBinaryOperator.ForUserDefined(
                BoundBinaryOperator.Translate(equivalentOperatorTokenKind),
                left.Type,
                right.Type,
                resultType,
                method);

            return new BoundBinaryExpression(left.Syntax!, left, op, right);
        }

        /// <summary>
        /// 6e-M21 Phase 1：二元数值公共计算类型（无损提升优先）。
        /// 浮点参与 → 更宽浮点方；纯整数 → 同符号取更宽；异号同宽 → 双倍宽有符号；
        /// 异号异宽 → 值域能覆盖者（signed 更宽取 signed，unsigned 更宽取 unsigned）。
        /// i64+u64 无 128 位支撑 → null（报运算符未定义）。移位结果 = 左操作数提升类型（小整数→i32），
        /// 计数随后归一到同一公共类型。
        /// </summary>
        private static TypeSymbol? GetBinaryNumericResultType(TypeSymbol left, TypeSymbol right, CoreSyntax.SyntaxKind operatorKind)
        {
            var raw = GetRawBinaryNumericResultType(left, right, operatorKind);
            if (raw == null)
            {
                return null;
            }

            // 统一归一化：任何落在 <32 位域的整数结果升到 32 位（运算符表仅注册 32/64 位算术）
            if (raw.IsInteger && !raw.IsPlaceholder128 && raw.BitWidth < 32 &&
                operatorKind != CoreSyntax.SyntaxKind.ShiftLeftToken && operatorKind != CoreSyntax.SyntaxKind.ShiftRightToken &&
                operatorKind != CoreSyntax.SyntaxKind.UnsignedShiftRightToken)
            {
                return raw.IsSigned ? TypeSymbol.Int32 : TypeSymbol.UInt32;
            }

            return raw;
        }

        private static TypeSymbol? GetRawBinaryNumericResultType(TypeSymbol left, TypeSymbol right, CoreSyntax.SyntaxKind operatorKind)
        {
            // decimal（128 位高精度）：双侧须经隐式转换归一到 decimal（整数/char→decimal 隐式）。
            // float/double/half 与 decimal 混算 C# 编译错误（无隐式转换，返回 null 由调用方报未定义运算符）。
            if (left == TypeSymbol.Decimal || right == TypeSymbol.Decimal)
            {
                if (left == TypeSymbol.Decimal && right == TypeSymbol.Decimal)
                {
                    return TypeSymbol.Decimal;
                }

                if (left == TypeSymbol.Decimal)
                {
                    return IsImplicitlyDecimalConvertible(right) ? TypeSymbol.Decimal : null;
                }

                return IsImplicitlyDecimalConvertible(left) ? TypeSymbol.Decimal : null;
            }

            // nint/nuint（原生整型）：与同符号的 ≥位宽 整型混算归一到原生（int→nint 无损隐式，`nint == 0` 字面量判定）
            if ((left == TypeSymbol.NativeInt32 && right == TypeSymbol.Int32) ||
                (right == TypeSymbol.NativeInt32 && left == TypeSymbol.Int32))
            {
                return TypeSymbol.NativeInt32;
            }

            if ((left == TypeSymbol.NativeUInt32 && right == TypeSymbol.Int32) ||
                (right == TypeSymbol.NativeUInt32 && left == TypeSymbol.Int32))
            {
                return TypeSymbol.NativeUInt32;
            }

            if ((left == TypeSymbol.NativeUInt32 && right == TypeSymbol.UInt32) ||
                (right == TypeSymbol.NativeUInt32 && left == TypeSymbol.UInt32))
            {
                return TypeSymbol.NativeUInt32;
            }

            if ((left == TypeSymbol.NativeInt32 && right == TypeSymbol.UInt32) ||
                (right == TypeSymbol.NativeInt32 && left == TypeSymbol.UInt32))
            {
                return TypeSymbol.NativeInt32;
            }

            if (operatorKind == CoreSyntax.SyntaxKind.ShiftLeftToken || operatorKind == CoreSyntax.SyntaxKind.ShiftRightToken ||
                operatorKind == CoreSyntax.SyntaxKind.UnsignedShiftRightToken)
            {
                return left.IsInteger && left.BitWidth < 32 ? TypeSymbol.Int32 : left;
            }

            if (left.IsFloat || right.IsFloat)
            {
                if (left.IsFloat && right.IsFloat)
                {
                    return left.BitWidth >= right.BitWidth ? left : right;
                }

                return left.IsFloat ? left : right;
            }

            if (left == right)
            {
                // 同型窄整型先升 32 位（C# 先升后算同构），其余保持
                if (left.IsInteger && !left.IsPlaceholder128 && left.BitWidth < 32)
                {
                    return left.IsSigned ? TypeSymbol.Int32 : TypeSymbol.UInt32;
                }

                return left;
            }

            if (left.IsSigned == right.IsSigned)
            {
                // C# 同构：位宽 <32 的同符号整数二元先升 32 位，避免 i16*i16 类中间截断
                if (left.BitWidth < 32 && right.BitWidth < 32)
                {
                    return left.IsSigned ? TypeSymbol.Int32 : TypeSymbol.UInt32;
                }

                return left.BitWidth >= right.BitWidth ? left : right;
            }

            var signed = left.IsSigned ? left : right;
            var unsigned = left.IsSigned ? right : left;

            if (signed.BitWidth > unsigned.BitWidth)
            {
                // 有符号更宽：值域完整覆盖无符号方
                return signed;
            }

            if (signed.BitWidth == unsigned.BitWidth)
            {
                // 同宽异号：升双倍宽有符号（i8+u8→i16 / i16+u16→i32 / i32+u32→i64）；64 位对无 128 支撑 → null
                return SignedTypeOfWidth(signed.BitWidth * 2);
            }

            // 无符号更宽：值域覆盖有符号方的非负域，取无符号（与 C# ulong 行为一致）
            return unsigned;
        }

        private static TypeSymbol? SignedTypeOfWidth(int bits) => bits switch
        {
            8 => TypeSymbol.Int8,
            16 => TypeSymbol.Int16,
            32 => TypeSymbol.Int32,
            64 => TypeSymbol.Int64,
            _ => null,
        };

        /// <summary>能否经 C# 隐式转换归一到 decimal（整数/char→decimal 隐式；float/double/half 显式不可隐）。</summary>
        private static bool IsImplicitlyDecimalConvertible(TypeSymbol type)
            => (type.IsInteger && !type.IsPlaceholder128) || type == TypeSymbol.Char;

        private static TypeSymbol? UnsignedTypeOfWidth(int bits) => bits switch
        {
            8 => TypeSymbol.UInt8,
            16 => TypeSymbol.UInt16,
            32 => TypeSymbol.UInt32,
            64 => TypeSymbol.UInt64,
            _ => null,
        };

        private BoundExpression BindConditionalExpression(ConditionalExpressionSyntax syntax)
        {
            var condition = BindExpression(syntax.Condition, TypeSymbol.Boolean);

            // 声明模式变量（switch 表达式 pattern arm 降级后的 `is int n ? n : 0`）
            DeclarePatternVariables(condition);

            var whenTrue = BindExpression(syntax.WhenTrue);
            var whenFalse = BindExpression(syntax.WhenFalse);

            TypeSymbol type;
            if (whenTrue.Type == whenFalse.Type)
            {
                type = whenTrue.Type;
            }
            else if (whenTrue.Type == TypeSymbol.Error || whenFalse.Type == TypeSymbol.Error)
            {
                type = whenTrue.Type == TypeSymbol.Error ? whenFalse.Type : whenTrue.Type;
            }
            else if (IsNumeric(whenTrue.Type) && IsNumeric(whenFalse.Type))
            {
                if (Conversion.Classify(whenTrue.Type, whenFalse.Type).IsImplicit)
                {
                    type = whenFalse.Type;
                }
                else if (Conversion.Classify(whenFalse.Type, whenTrue.Type).IsImplicit)
                {
                    type = whenTrue.Type;
                }
                else
                {
                    _diagnostics.ReportCannotConvert(syntax.WhenFalse.Location, whenFalse.Type, whenTrue.Type);
                    return new BoundErrorExpression(syntax);
                }
            }
            else if (whenTrue.Type == TypeSymbol.Null && IsNullableReferenceType(whenFalse.Type))
            {
                // 6e-M19 M5-a：cond ? null : obj → obj 类型（null 分支随后隐式转换）
                type = whenFalse.Type;
            }
            else if (whenFalse.Type == TypeSymbol.Null && IsNullableReferenceType(whenTrue.Type))
            {
                type = whenTrue.Type;
            }
            else
            {
                _diagnostics.ReportCannotConvert(syntax.WhenFalse.Location, whenFalse.Type, whenTrue.Type);
                return new BoundErrorExpression(syntax);
            }

            var convertedWhenTrue = BindConversion(syntax.WhenTrue.Location, whenTrue, type);
            var convertedWhenFalse = BindConversion(syntax.WhenFalse.Location, whenFalse, type);

            return new BoundConditionalExpression(syntax, condition, convertedWhenTrue, convertedWhenFalse);
        }

        private BoundExpression BindCallExpression(CallExpressionSyntax syntax)
        {
            // 泛型方法显式实参调用（6e-M20）：`Swap<int>(a, b)` → 实例化具体方法
            if (syntax.TypeArguments != null)
            {
                return BindGenericMethodCall(syntax);
            }

            // 优先于强制转换简写：若标识符是已知函数/方法，按调用解析，
            // 避免与类型名同名（如 .NET System.HashCode）时 `HashCode(x)` 被误判为 (HashCode)x 转换
            if (!IsFunctionName(syntax.Identifier.Text) &&
                syntax.Arguments.Count == 1 &&
                LookupType(syntax.Identifier.Text) is TypeSymbol type)
            {
                return BindConversion(syntax.Arguments[0], type, allowExplicit: true);
            }

            // 函数值间接调用（6e-M22 C4/D-B）：`f(x)` —— 标识符解析为函数类型或 delegate 类型的变量/参数
            if (_scope.TryLookupSymbol(syntax.Identifier.Text) is VariableSymbol calleeVariable)
            {
                FunctionTypeSymbol? calleeFnType = calleeVariable.Type switch
                {
                    FunctionTypeSymbol ft => ft,
                    NamedTypeSymbol { TypeKind: TypeKind.Delegate } dc => dc.DelegateSignature(),
                    _ => null,
                };

                if (calleeFnType != null)
                {
                    return BindFunctionValueInvocation(
                        syntax.Identifier.Location,
                        syntax.Identifier.Text,
                        syntax.Arguments,
                        new BoundVariableExpression(syntax, calleeVariable),
                        calleeFnType);
                }
            }

            // 6e-M22 C5+ 多播：类内触发 `e(args)` 已在语句级拦截（BindEventRaise）。
            // 非语句位置的事件名调用走通用查找，报 not-a-function（事件不可作值）。

            var boundArguments = ImmutableArray.CreateBuilder<BoundExpression>();

            foreach (var argument in syntax.Arguments)
            {
                var boundArgument = BindExpression(argument);
                boundArguments.Add(boundArgument);
            }

            // 候选：裸函数（含重载）→ using 命名空间函数 → using static 类静态方法 → 类内方法
            var candidates = _scope.TryLookupFunctions(syntax.Identifier.Text);
            if (candidates is { Length: 0 })
            {
                // 被同名非函数符号遮蔽（变量/类型）：报 not-a-function
                _diagnostics.ReportNotAFunction(syntax.Identifier.Location, syntax.Identifier.Text);
                return new BoundErrorExpression(syntax);
            }

            if (candidates == null)
            {
                foreach (var ns in _usingNamespaces)
                {
                    var usingCandidates = _scope.TryLookupNamespaceFunctions(ns, syntax.Identifier.Text);
                    if (usingCandidates != null)
                    {
                        candidates = usingCandidates;
                        break;
                    }
                }
            }

            // `using static <类>`：导入类静态方法为裸名（6e-M18，仅类，C# 同构）
            if (candidates == null)
            {
                foreach (var target in _usingStatics)
                {
                    var usingStatic = LookupUsingStaticMethods(target, syntax.Identifier.Text);
                    if (usingStatic != null)
                    {
                        candidates = usingStatic;
                        break;
                    }
                }
            }

            // 类方法内：裸方法调用解析为本类方法（this.Method()；6e-M18 按参数类型解析重载）
            if (candidates == null && _currentClass != null)
            {
                var classMethods = _currentClass.GetMethods(syntax.Identifier.Text)
                    .Where(m => IsAccessibleMember(m.Visibility, _currentClass))
                    .ToImmutableArray();
                if (!classMethods.IsEmpty)
                {
                    var classMethod = ResolveMemberOverload(syntax.Identifier.Location, syntax.Identifier.Text, classMethods, boundArguments.ToImmutable());
                    if (classMethod != null)
                    {
                        return BindMemberCall(syntax, new BoundThisExpression(syntax, _currentClass), classMethod);
                    }
                }
            }

            if (candidates == null)
            {
                _diagnostics.ReportUndefinedFunction(syntax.Identifier.Location, syntax.Identifier.Text);
                return new BoundErrorExpression(syntax);
            }

            var nonGenericCandidates = candidates.Value.Where(f => !f.IsGenericMethod).ToImmutableArray();
            var genericCandidates = candidates.Value.Where(f => f.IsGenericMethod && f.TypeParameters.Length > 0).ToImmutableArray();
            var function = nonGenericCandidates.Length > 0
                ? ResolveOverload(syntax, nonGenericCandidates, boundArguments.ToImmutable())
                : null;

            // 阶段 1：泛型方法无显式类型实参——优先非泛型候选，未命中则从实参类型推断并实例化。
            if (function == null && genericCandidates.Length > 0)
            {
                foreach (var genericCandidate in genericCandidates)
                {
                    if (TryInferTypeArguments(genericCandidate, boundArguments.ToImmutable(), out var inferred))
                    {
                        var instantiated = InstantiateGenericMethodCore(syntax.Identifier.Location, syntax.Identifier.Text, genericCandidate, inferred, syntax.Arguments.Count);
                        if (instantiated != null)
                        {
                            return new BoundCallExpression(syntax, instantiated, BindGenericMethodArguments(syntax.Arguments, instantiated));
                        }
                    }
                }

                _diagnostics.ReportError(syntax.Identifier.Location, $"无法从实参推断泛型方法 '{syntax.Identifier.Text}' 的类型实参，请显式指定（如 {syntax.Identifier.Text}<类型>(...)）。");
                return new BoundErrorExpression(syntax);
            }

            if (function == null)
            {
                return new BoundErrorExpression(syntax);
            }

            var namedValues = new Dictionary<string, BoundExpression>();
            var positionalValues = new List<BoundExpression>();
            var hasNamedArgument = false;
            for (var k = 0; k < syntax.Arguments.Count; k++)
            {
                if (syntax.Arguments[k] is NamedArgumentExpressionSyntax namedArgument)
                {
                    hasNamedArgument = true;
                    namedValues[namedArgument.Identifier.Text] = boundArguments[k];
                }
                else
                {
                    positionalValues.Add(boundArguments[k]);
                }
            }

            var reordered = ImmutableArray.CreateBuilder<BoundExpression>(function.Parameters.Length);
            var positionalIndex = 0;
            for (var i = 0; i < function.Parameters.Length; i++)
            {
                var parameter = function.Parameters[i];
                if (parameter.IsParams)
                {
                    // params 尾参（语言后置件）：正规形式（直接数组实参）或展开形式（收集命名值 + 余下位置实参打包）
                    reordered.Add(BuildParamsArgument(syntax, parameter, namedValues, hasNamedArgument, positionalValues, ref positionalIndex));
                    continue;
                }

                if (hasNamedArgument && namedValues.TryGetValue(parameter.Name, out var namedValue))
                {
                    reordered.Add(BindArgumentConversion(namedValue.Syntax?.Location ?? syntax.Location, namedValue, parameter));
                }
                else if (positionalIndex < positionalValues.Count)
                {
                    reordered.Add(BindArgumentConversion(positionalValues[positionalIndex].Syntax?.Location ?? syntax.Location, positionalValues[positionalIndex], parameter));
                    positionalIndex++;
                }
                else if (parameter.HasDefaultValue)
                {
                    reordered.Add(new BoundLiteralExpression(syntax, parameter.DefaultValue!, parameter.Type));
                }
            }
            ReportObsoleteUsage(syntax.Location, function);
            return new BoundCallExpression(syntax, function, reordered.ToImmutable());
        }

        /// <summary>命名实参重排（语言后置件）：成员方法/构造器/重载调用共用——命名按形参名、未命名按位置、可选缺省补默认值。</summary>
        private ImmutableArray<BoundExpression> ReorderCallArguments(
            CoreSyntax.SyntaxNode syntax,
            CoreSyntax.SeparatedSyntaxList<ExpressionSyntax> argumentSyntaxes,
            ImmutableArray<BoundExpression> boundArguments,
            ImmutableArray<ParameterSymbol> parameters,
            Func<TextLocation, BoundExpression, ParameterSymbol, BoundExpression> convert)
        {
            var namedValues = new Dictionary<string, BoundExpression>();
            var positionalValues = new List<BoundExpression>();
            var hasNamedArgument = false;
            for (var k = 0; k < argumentSyntaxes.Count; k++)
            {
                if (argumentSyntaxes[k] is NamedArgumentExpressionSyntax namedArgument)
                {
                    hasNamedArgument = true;
                    namedValues[namedArgument.Identifier.Text] = boundArguments[k];
                }
                else
                {
                    positionalValues.Add(boundArguments[k]);
                }
            }

            var reordered = ImmutableArray.CreateBuilder<BoundExpression>(parameters.Length);
            var positionalIndex = 0;
            for (var i = 0; i < parameters.Length; i++)
            {
                var parameter = parameters[i];

                // params 形参：正规形式（直接数组实参）或其后全部位实参折叠为数组（与顶层/命名空间函数路径同构）
                if (parameter.IsParams)
                {
                    reordered.Add(BuildParamsArgument(syntax, parameter, namedValues, hasNamedArgument, positionalValues, ref positionalIndex));
                    continue;
                }

                if (hasNamedArgument && namedValues.TryGetValue(parameter.Name, out var namedValue))
                {
                    reordered.Add(convert(namedValue.Syntax?.Location ?? syntax.Location, namedValue, parameter));
                }
                else if (positionalIndex < positionalValues.Count)
                {
                    reordered.Add(convert(positionalValues[positionalIndex].Syntax?.Location ?? syntax.Location, positionalValues[positionalIndex], parameter));
                    positionalIndex++;
                }
                else if (parameter.HasDefaultValue)
                {
                    reordered.Add(new BoundLiteralExpression(syntax, parameter.DefaultValue!, parameter.Type));
                }
            }

            return reordered.ToImmutable();
        }

        /// <summary>判断标识符是否为可调用函数/方法名（裸调用 `Foo(args)` 应走调用而非转换简写；避免与类型名同名冲突）。</summary>
        private bool IsFunctionName(string name)
        {
            if (_scope.TryLookupFunctions(name) is { Length: > 0 })
            {
                return true;
            }

            if (_currentClass != null && !_currentClass.GetMethods(name).IsEmpty)
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// params 实参构建：单个数组实参且可隐式转换为形参数组类型时走正规形式直接传递；
        /// 否则收集命名 params 值与余下位置实参，逐个转换为元素类型并打包成数组（展开形式）。
        /// </summary>
        private BoundExpression BuildParamsArgument(
            CoreSyntax.SyntaxNode syntax,
            ParameterSymbol parameter,
            Dictionary<string, BoundExpression> namedValues,
            bool hasNamedArgument,
            List<BoundExpression> positionalValues,
            ref int positionalIndex)
        {
            var elementType = parameter.Type.ElementType ?? TypeSymbol.Int32;
            BoundExpression? paramsNamedValue = null;
            var hasParamsNamed = hasNamedArgument && namedValues.TryGetValue(parameter.Name, out paramsNamedValue);

            // 正规形式（命名）：`M(values: arr)`，数组类型直接匹配且无剩余位置实参
            if (hasParamsNamed && positionalIndex >= positionalValues.Count &&
                TryGetImplicitConversion(paramsNamedValue!.Type, parameter.Type))
            {
                return BindConversion(paramsNamedValue.Syntax?.Location ?? syntax.Location, paramsNamedValue, parameter.Type);
            }

            // 正规形式（位置）：单个剩余实参可隐式转换为数组类型 → 直接传入
            if (!hasParamsNamed && positionalValues.Count - positionalIndex == 1 &&
                TryGetImplicitConversion(positionalValues[positionalIndex].Type, parameter.Type))
            {
                var normalArgument = positionalValues[positionalIndex++];
                return BindConversion(normalArgument.Syntax?.Location ?? syntax.Location, normalArgument, parameter.Type);
            }

            var items = ImmutableArray.CreateBuilder<BoundExpression>();
            if (hasParamsNamed)
            {
                items.Add(BindConversion(paramsNamedValue!.Syntax?.Location ?? syntax.Location, paramsNamedValue, elementType));
            }

            while (positionalIndex < positionalValues.Count)
            {
                var argument = positionalValues[positionalIndex];
                items.Add(BindConversion(argument.Syntax?.Location ?? syntax.Location, argument, elementType));
                positionalIndex++;
            }

            return new BoundArrayCreationExpression(
                syntax,
                parameter.Type,
                new BoundLiteralExpression(syntax, items.Count, TypeSymbol.Int32),
                items.ToImmutable());
        }

        private static bool TryGetImplicitConversion(TypeSymbol from, TypeSymbol to)
        {
            var conversion = Conversion.Classify(from, to);
            return conversion.Exists && conversion.IsImplicit;
        }

        /// <summary>
        /// 重载解析：参数量过滤 → 隐式转换可行性（Any 通吃，显式不参与）→ 计分（identity&lt;implicit）选最佳；
        /// 无可行报无匹配重载；并列最低报歧义。
        /// </summary>
        private FunctionSymbol? ResolveOverload(CallExpressionSyntax syntax, ImmutableArray<FunctionSymbol> candidates, ImmutableArray<BoundExpression> arguments)
        {
            if (candidates.Length == 1)
            {
                var only = candidates[0];
                if (!ArgumentCountFits(only.Parameters, arguments.Length))
                {
                    ReportArgumentCountMismatch(syntax, only);
                    return null;
                }

                return only;
            }

            return ResolveOverloadByScore(syntax.Identifier.Location, syntax.Identifier.Text, candidates, arguments);
        }

        /// <summary>实例方法同签名判定（名 + 形参类型/byref，用于继承链 override 去重）。</summary>
        private static bool SameMethodSignature(FunctionSymbol a, FunctionSymbol b)
        {
            if (a.Name != b.Name || a.Parameters.Length != b.Parameters.Length)
            {
                return false;
            }

            for (var i = 0; i < a.Parameters.Length; i++)
            {
                if (a.Parameters[i].Type != b.Parameters[i].Type ||
                    a.Parameters[i].IsByRef != b.Parameters[i].IsByRef ||
                    a.Parameters[i].IsRef != b.Parameters[i].IsRef ||
                    a.Parameters[i].IsOut != b.Parameters[i].IsOut)
                {
                    return false;
                }
            }

            return true;
        }

        private FunctionSymbol? ResolveMemberOverload(TextLocation location, string name, ImmutableArray<FunctionSymbol> candidates, ImmutableArray<BoundExpression> arguments)
        {
            // 继承链上的 override 与基类虚方法同签名：只保留最派生实现（GetMethods 由派生到基类），
            // 避免裸调用 `Invalidate()` 在「重写 + 基类 + 重载」时被误判为歧义。
            if (candidates.Length > 1)
            {
                var deduped = ImmutableArray.CreateBuilder<FunctionSymbol>();
                foreach (var candidate in candidates)
                {
                    var duplicate = false;
                    foreach (var kept in deduped)
                    {
                        if (SameMethodSignature(kept, candidate))
                        {
                            duplicate = true;
                            break;
                        }
                    }

                    if (!duplicate)
                    {
                        deduped.Add(candidate);
                    }
                }

                candidates = deduped.ToImmutable();
            }

            if (candidates.Length == 1)
            {
                var only = candidates[0];
                if (!ArgumentCountFits(only.Parameters, arguments.Length))
                {
                    _diagnostics.ReportWrongArgumentCount(location, name, only.Parameters.Length, arguments.Length);
                    return null;
                }

                return only;
            }

            return ResolveOverloadByScore(location, name, candidates, arguments);
        }

        private FunctionSymbol? ResolveOverloadByScore(TextLocation location, string name, ImmutableArray<FunctionSymbol> candidates, ImmutableArray<BoundExpression> arguments)
        {
            var viable = new List<(FunctionSymbol Function, int Score, int ExpandedForm)>();
            foreach (var candidate in candidates)
            {
                if (!ArgumentCountFits(candidate.Parameters, arguments.Length))
                {
                    continue;
                }

                var paramsIndex = ParamArrayIndex(candidate.Parameters);
                var score = 0;
                // 零实参的 params 亦属展开形式（非 params 零参重载优先）；同分时正规形式优先于展开形式
                var expandedForm = paramsIndex >= 0 && arguments.Length <= paramsIndex ? 1 : 0;
                var ok = true;
                for (var i = 0; i < arguments.Length; i++)
                {
                    var effectiveIndex = i < candidate.Parameters.Length ? i : paramsIndex;
                    if (effectiveIndex < 0)
                    {
                        ok = false;
                        break;
                    }

                    var parameter = candidate.Parameters[effectiveIndex];
                    var expandedElement = false;
                    if (paramsIndex >= 0 && i >= paramsIndex)
                    {
                        // params 形参两种适用形态：正规形式（单个数组实参）与展开形式（按元素类型转换）
                        var normalForm = i == paramsIndex && i == arguments.Length - 1 &&
                                         TryGetImplicitConversion(arguments[i].Type, parameter.Type);
                        if (normalForm)
                        {
                            // 正规形式：参数类型即数组类型
                        }
                        else
                        {
                            expandedElement = true;
                            expandedForm = 1;
                        }
                    }

                    // byref 对应过滤（6e-M23 R3）：修饰符不匹配的候选直接出局（f(i32) 与 f(out i32) 不构成歧义）
                    if (parameter.IsByRef != arguments[i] is BoundByRefArgument)
                    {
                        ok = false;
                        break;
                    }

                    if (arguments[i] is BoundByRefArgument wrapped &&
                        wrapped.IsRef != parameter.IsRef)
                    {
                        ok = false;
                        break;
                    }

                    var targetType = expandedElement ? (parameter.Type.ElementType ?? TypeSymbol.Int32) : parameter.Type;
                    var conversion = Conversion.Classify(arguments[i].Type, targetType);
                    if (!conversion.Exists || !conversion.IsImplicit)
                    {
                        ok = false;
                        break;
                    }

                    if (!conversion.IsIdentity)
                    {
                        score++;
                    }
                }

                if (ok)
                {
                    viable.Add((candidate, score, expandedForm));
                }
            }

            if (viable.Count == 0)
            {
                _diagnostics.ReportNoMatchingOverload(location, name);
                return null;
            }

            var minScore = viable.Min(v => v.Score);
            var minExpandedForm = viable.Where(v => v.Score == minScore).Min(v => v.ExpandedForm);
            var best = viable.Where(v => v.Score == minScore && v.ExpandedForm == minExpandedForm).ToList();
            if (best.Count == 1)
            {
                return best[0].Function;
            }

            // C# better conversion target（§12.6.4.7）：同分候选按参数目标"更靠近源"决胜——
            // 目标可被对方隐式转换（T1→T2 存在且 T2→T1 无）者更优（实测：byte 实参选 short>int、
            // uint>long、int 实参选 long>double）。未被任何同分候选支配者入最优集。
            var optimal = new List<FunctionSymbol>();
            foreach (var candidate in best)
            {
                var dominated = false;
                foreach (var other in best)
                {
                    if (ReferenceEquals(other.Function, candidate.Function))
                    {
                        continue;
                    }

                    if (CompareOverloadTargets(other.Function, candidate.Function, arguments) > 0)
                    {
                        dominated = true;
                        break;
                    }
                }

                if (!dominated)
                {
                    optimal.Add(candidate.Function);
                }
            }

            if (optimal.Count == 1)
            {
                return optimal[0];
            }

            _diagnostics.ReportAmbiguousInvocation(location, name);
            return null;
        }

        /// <summary>比较两个同分候选的"参数目标更优"和：&gt;0 表示 f1 更优。数值目标按 numeric conversion
        /// rank（Roslyn getNumericConversionRank 同构，rank 更小即转换链更靠近源者更优——实测 C#：
        /// byte 实参选 short&gt;int、uint&gt;long；int 实参选 long&gt;double）。非数值参数不参与。</summary>
        private static int CompareOverloadTargets(FunctionSymbol f1, FunctionSymbol f2, ImmutableArray<BoundExpression> arguments)
        {
            var sum = 0;
            for (var i = 0; i < arguments.Length; i++)
            {
                if (i >= f1.Parameters.Length || i >= f2.Parameters.Length)
                {
                    continue;
                }

                var r1 = NumericPromotionRank(f1.Parameters[i].Type);
                var r2 = NumericPromotionRank(f2.Parameters[i].Type);
                if (r1 < 0 || r2 < 0)
                {
                    continue;
                }

                if (r1 < r2)
                {
                    sum++;
                }
                else if (r1 > r2)
                {
                    sum--;
                }
            }

            return sum;
        }

        /// <summary>数值类型转换 rank（C# 隐式数值转换链序；越靠前越窄/越靠近源，重载解析更优）。
        /// 非数值（char/bool/string/类/enum）返回 -1。</summary>
        private static int NumericPromotionRank(TypeSymbol type)
        {
            if (type == TypeSymbol.Int8) return 0;
            if (type == TypeSymbol.UInt8) return 1;
            if (type == TypeSymbol.Int16) return 2;
            if (type == TypeSymbol.UInt16) return 3;
            if (type == TypeSymbol.Int32) return 4;
            if (type == TypeSymbol.UInt32) return 5;
            if (type == TypeSymbol.Int64) return 6;
            if (type == TypeSymbol.UInt64) return 7;
            if (type == TypeSymbol.Float) return 8;
            if (type == TypeSymbol.Double) return 9;
            // decimal：整数→decimal 隐式，故需有向 rank 落后于 double（>9），使更窄目标（int 等）经
            // CompareOverloadTargets 支配它（int→decimal 隐式而 decimal→int 显式）。half 无隐式来源不入链。
            if (type == TypeSymbol.Decimal) return 10;
            return -1;
        }

        private void ReportArgumentCountMismatch(CallExpressionSyntax syntax, FunctionSymbol function)
        {
            TextSpan span;
            if (syntax.Arguments.Count > function.Parameters.Length)
            {
                CoreSyntax.SyntaxNode firstExceedingNode;
                if (function.Parameters.Length > 0)
                {
                    firstExceedingNode = syntax.Arguments.GetSeparator(function.Parameters.Length - 1);
                }
                else
                {
                    firstExceedingNode = syntax.Arguments[0];
                }

                var lastExceedingArgument = syntax.Arguments[syntax.Arguments.Count - 1];
                span = TextSpan.FromBounds(firstExceedingNode.Span.Start, lastExceedingArgument.Span.End);
            }
            else
            {
                span = syntax.CloseParenthesisToken.Span;
            }

            var location = new TextLocation(syntax.SyntaxTree.Text, span);
            var expectedCount = HasParamsTail(function.Parameters) ? MinArgumentCount(function.Parameters) : function.Parameters.Length;
            _diagnostics.ReportWrongArgumentCount(location, function.Name, expectedCount, syntax.Arguments.Count);
        }

        private BoundExpression BindMemberCall(CallExpressionSyntax syntax, BoundExpression target, FunctionSymbol method)
        {
            var boundArguments = ImmutableArray.CreateBuilder<BoundExpression>();

            foreach (var argument in syntax.Arguments)
            {
                boundArguments.Add(BindExpression(argument));
            }

            if (!ArgumentCountFits(method.Parameters, syntax.Arguments.Count))
            {
                _diagnostics.ReportWrongArgumentCount(syntax.Identifier.Location, method.Name, MinArgumentCount(method.Parameters), syntax.Arguments.Count);
                return new BoundErrorExpression(syntax);
            }

            var reorderedArguments = ReorderCallArguments(syntax, syntax.Arguments, boundArguments.ToImmutable(), method.Parameters, BindArgumentConversion);
            return new BoundMemberCallExpression(syntax, target, method.Name, reorderedArguments, method.ReturnType, method);
        }

        private BoundExpression BindConversion(ExpressionSyntax syntax, TypeSymbol type, bool allowExplicit = false)
        {
            // 期望类型下推（6e-M22 C4）：lambda 字面量在目标函数类型位置按目标签名提升
            if (type is FunctionTypeSymbol expectedFunction && syntax.Kind == CoreSyntax.SyntaxKind.LambdaExpression)
            {
                var lambdaValue = BindLambdaExpression((LambdaExpressionSyntax)syntax, expectedFunction);
                if (lambdaValue.Type != type && lambdaValue.Type != TypeSymbol.Error)
                {
                    _diagnostics.ReportCannotConvert(syntax.Location, lambdaValue.Type, type);
                    return new BoundErrorExpression(syntax);
                }

                return lambdaValue;
            }

            // 6e-M22 D-A：目标为 delegate 类时提取 Invoke 签名作为函数类型（复用函数值管道）
            if (type is NamedTypeSymbol { TypeKind: TypeKind.Delegate } delegateClass)
            {
                var delegateSignature = delegateClass.DelegateSignature();
                if (delegateSignature == null)
                {
                    _diagnostics.ReportError(syntax.Location, $"delegate 类 '{delegateClass.Name}' 缺少 Invoke 方法。");
                    return new BoundErrorExpression(syntax);
                }

                if (syntax.Kind == CoreSyntax.SyntaxKind.LambdaExpression)
                {
                    var lambdaValue = BindLambdaExpression((LambdaExpressionSyntax)syntax, delegateSignature);
                    if (lambdaValue.Type != delegateSignature && lambdaValue.Type != TypeSymbol.Error)
                    {
                        _diagnostics.ReportCannotConvert(syntax.Location, lambdaValue.Type, delegateSignature);
                        return new BoundErrorExpression(syntax);
                    }

                    return lambdaValue;
                }

                // 方法组/命名函数 → delegate 类型
                if (syntax.Kind == CoreSyntax.SyntaxKind.NameExpression)
                {
                    var asValue = TryBindNameAsFunctionValue((NameExpressionSyntax)syntax);
                    if (asValue != null)
                    {
                        // 6e-M22 委托真实类型化：方差赋值兼容（方法组/命名函数 → 具名 delegate）
                        if (!FunctionVariance.IsVarianceCompatible(asValue.Type, delegateSignature))
                        {
                            _diagnostics.ReportCannotConvert(syntax.Location, asValue.Type, delegateSignature);
                            return new BoundErrorExpression(syntax);
                        }

                        return asValue;
                    }
                }
            }

            // 方法组到函数类型的转换（6e-M22 C4）：命名方法/实例方法引用 → 一等函数值
            if (type is FunctionTypeSymbol functionTarget && syntax.Kind == CoreSyntax.SyntaxKind.NameExpression)
            {
                var asValue = TryBindNameAsFunctionValue((NameExpressionSyntax)syntax);
                if (asValue != null)
                {
                    if (asValue.Type != functionTarget)
                    {
                        _diagnostics.ReportCannotConvert(syntax.Location, asValue.Type, functionTarget);
                        return new BoundErrorExpression(syntax);
                    }

                    return asValue;
                }
            }

            var expression = BindExpression(syntax);

            return BindConversion(syntax.Location, expression, type, allowExplicit);
        }

        /// <summary>裸名 → 函数值尝试（6e-M22 C4）：恰一候选的非构造函数；否则 null 回落常规绑定。</summary>
        private BoundFunctionValueExpression? TryBindNameAsFunctionValue(NameExpressionSyntax syntax)
        {
            var name = syntax.IdentifierToken.Text;
            var candidates = _scope.TryLookupFunctions(name);
            if (candidates == null)
            {
                return null;
            }

            var functions = candidates.Value.Where(f => !f.IsConstructor).ToImmutableArray();
            if (functions.Length != 1)
            {
                return null;
            }

            return CreateFunctionValue(syntax, receiver: null, functions[0]) as BoundFunctionValueExpression;
        }

        /// <summary>函数值间接调用共享核心（6e-M22 C4）：元数校验 + 实参转换 + Invocation 节点。</summary>
        private BoundExpression BindFunctionValueInvocation(TextLocation errorLocation, string displayName, CoreSyntax.SeparatedSyntaxList<ExpressionSyntax> argumentSyntaxes, BoundExpression callee, FunctionTypeSymbol functionType)
        {
            if (functionType.ParameterTypes.Length != argumentSyntaxes.Count)
            {
                _diagnostics.ReportWrongArgumentCount(errorLocation, displayName, functionType.ParameterTypes.Length, argumentSyntaxes.Count);
                return new BoundErrorExpression(callee.Syntax!);
            }

            var boundArguments = ImmutableArray.CreateBuilder<BoundExpression>();
            for (var i = 0; i < argumentSyntaxes.Count; i++)
            {
                var boundArgument = BindExpression(argumentSyntaxes[i]);
                if (boundArgument is BoundByRefArgument)
                {
                    _diagnostics.ReportFunctionTypeByRefParameter(argumentSyntaxes[i].Location);
                    return new BoundErrorExpression(callee.Syntax!);
                }

                boundArguments.Add(BindConversion(argumentSyntaxes[i].Location, boundArgument, functionType.ParameterTypes[i]));
            }

            return new BoundInvocationExpression(callee.Syntax!, callee, boundArguments.ToImmutable(), functionType.ReturnType);
        }

        private BoundExpression BindConversion(TextLocation diagnosticLocation, BoundExpression expression, TypeSymbol type, bool allowExplicit = false)
        {
            // 6e-M22 D-A：delegate 类目标——函数值与 delegate 类型的结构兼容（同表示，类型身份编译期）
            // 6e-M22 委托真实类型化：方差赋值兼容（参数逆变 + 返回协变，Reference-preserving）
            // M5：泛型 delegate 实例化同真实化（TypeKind 透传 + 单态化 TypeDef），不再按 fnty 直通
            if (type is NamedTypeSymbol { TypeKind: TypeKind.Delegate } delegateTarget &&
                delegateTarget.DelegateSignature() is { } delegateSignature &&
                FunctionVariance.IsVarianceCompatible(expression.Type, delegateSignature))
            {
                return new BoundConversionExpression(expression.Syntax!, delegateTarget, expression);
            }

            var conversion = Conversion.Classify(expression.Type, type);
            if (!conversion.Exists)
            {
                // 内建转换表未命中 → 回落用户定义转换运算符（C# §10.5 用户转换）：
                // 隐式位置只认 op_Implicit；显式位置（显式转换/强制转换/显式构造）额外认 op_Explicit。
                if (TryBindUserDefinedConversion(expression, type, allowExplicit, out var userDefined))
                {
                    return userDefined!;
                }

                if (expression.Type != TypeSymbol.Error && type != TypeSymbol.Error)
                {
                    _diagnostics.ReportCannotConvert(diagnosticLocation, expression.Type, type);
                }

                return new BoundErrorExpression(expression.Syntax);
            }

            if (!allowExplicit && conversion.IsExplicit)
            {
                // 6e-M21 Phase 4：范围内整数常量允许隐式窄化（C# 同构：ushort x = 60000）。
                // 覆盖 i8/i16/u8/u16/u32；byte 沿用既有专属消息，其余走通用消息。
                if (IsNarrowIntegerTarget(type) && TryGetIntegerConstant(expression, out var constValue))
                {
                    if (!FitsInIntegerType(constValue, type))
                    {
                        if (type == TypeSymbol.UInt8)
                        {
                            _diagnostics.ReportByteConstantOutOfRange(diagnosticLocation, (int)constValue);
                        }
                        else
                        {
                            _diagnostics.ReportConstantOutOfRange(diagnosticLocation, constValue, type.Name);
                        }
                    }
                }
                else
                {
                    _diagnostics.ReportCannotConvertImplicitly(diagnosticLocation, expression.Type, type);
                }
            }

            if (conversion.IsIdentity)
            {
                return expression;
            }

            return new BoundConversionExpression(expression.Syntax, type, expression);
        }

        /// <summary>
        /// 用户定义转换运算符回落：查 <see cref="OperatorRegistry"/> 的 <c>op_Implicit</c>，
        /// 显式位置（<paramref name="allowExplicit"/>）再查 <c>op_Explicit</c>。
        /// 命中即产出一个 <see cref="BoundCallExpression"/>（转换运算符恒 static，无接收者）。
        /// </summary>
        private bool TryBindUserDefinedConversion(
            BoundExpression expression,
            TypeSymbol target,
            bool allowExplicit,
            out BoundExpression? result)
        {
            result = null;

            if (expression.Type == TypeSymbol.Error || target == TypeSymbol.Error)
            {
                return false;
            }

            // 恒等/继承关系不走转换运算符（内建表已覆盖）
            var method = _operators.ResolveConversion(OperatorKind.ImplicitConversion, expression.Type, target)
                         ?? (allowExplicit
                             ? _operators.ResolveConversion(OperatorKind.ExplicitConversion, expression.Type, target)
                             : null);

            if (method == null)
            {
                return false;
            }

            result = new BoundCallExpression(
                expression.Syntax!,
                method,
                ImmutableArray.Create<BoundExpression>(expression));
            return true;
        }

        private VariableSymbol BindVariableDeclaration(CoreSyntax.SyntaxToken identifier, bool isReadOnly, TypeSymbol type, BoundConstant? constant = null)
        {
            var name = identifier.Text ?? "?";
            var declare = !identifier.IsMissing;
            var variable = _function == null
                ? (VariableSymbol)new GlobalVariableSymbol(name, isReadOnly, type, constant)
                : new LocalVariableSymbol(name, isReadOnly, type, constant);

            if (declare && !_scope.TryDeclareVariable(variable))
            {
                _diagnostics.ReportSymbolAlreadyDeclared(identifier.Location, name);
            }

            return variable;
        }

        private VariableSymbol? BindVariableReference(CoreSyntax.SyntaxToken identifierToken)
        {
            var name = identifierToken.Text;

            switch (_scope.TryLookupSymbol(name))
            {
                case VariableSymbol variable:
                    return variable;
                case null:
                    _diagnostics.ReportUndefinedVariable(identifierToken.Location, name);
                    return null;
                default:
                    _diagnostics.ReportNotAVariable(identifierToken.Location, name);
                    return null;
            }
        }

        /// <summary>阶段 4：扩展方法——成员调用失败时，查找 this 修饰首参匹配的静态方法，包装为静态调用。</summary>
        private BoundExpression? TryBindExtensionMethodCall(
            MemberCallExpressionSyntax syntax,
            BoundExpression boundExpression,
            string identifier,
            ImmutableArray<BoundExpression> boundArguments)
        {
            if (_extensionMethods.Count == 0) return null;

            var receiverType = boundExpression.Type;
            var candidates = ImmutableArray.CreateBuilder<FunctionSymbol>();

            foreach (var method in _extensionMethods)
            {
                if (method.Name != identifier) continue;
                if (method.Parameters.Length < 1) continue;
                if (!IsAccessibleMember(method.Visibility, method.ContainingClass!)) continue;
                if (method.Parameters[0].IsOut || method.Parameters[0].IsRef) continue;

                var firstParamType = method.Parameters[0].Type;
                if (firstParamType == receiverType || IsImplicitlyConvertible(receiverType, firstParamType))
                {
                    candidates.Add(method);
                }
            }

            if (candidates.Count == 0) return null;

            var staticArguments = ImmutableArray.CreateBuilder<BoundExpression>();
            staticArguments.Add(boundExpression);
            foreach (var arg in boundArguments)
            {
                staticArguments.Add(arg);
            }

            var resolved = ResolveMemberOverload(syntax.IdentifierToken.Location, identifier, candidates.ToImmutable(), staticArguments.ToImmutable());
            if (resolved == null) return null;

            var arguments = ImmutableArray.CreateBuilder<BoundExpression>();
            for (var i = 0; i < staticArguments.Count; i++)
            {
                var loc = i == 0 ? boundExpression.Syntax.Location : syntax.Arguments[i - 1].Location;
                arguments.Add(BindConversion(loc, staticArguments[i], resolved.Parameters[i].Type));
            }

            var staticType = LookupType(resolved.ContainingClass!.Name) as NamedTypeSymbol ?? resolved.ContainingClass!;
            return new BoundMemberCallExpression(syntax, new BoundStaticTypeExpression(syntax.Expression, staticType), identifier, arguments.ToImmutable(), resolved.ReturnType, resolved);
        }

        private static bool IsImplicitlyConvertible(TypeSymbol from, TypeSymbol to)
        {
            if (from == to) return true;
            if (to == NamedTypeSymbol.SystemObject) return true;
            return false;
        }

    }
}
