# Changelog

> 状态：✅ 生效（2026-09-06）
> 定位：面向用户的近期变更流水（里程碑粒度）；完整提交历史见 git。
> 相关：[docs/README.md](docs/README.md)、[docs-dev/开发计划.md](docs-dev/开发计划.md)（阶段路线图总计）

---

---

## 未发布（2026-12-27）

### P2 第二十片：补齐 IL 栈操作/前缀 opcode 表与汇编器栈模型 + `sizeof(用户 struct)` 真实发射 ✅
- **范围**：补齐 `Ldobj/Stobj/Cpobj/Initblk/Cpblk/Localloc/Ldtoken/Ckfinite/Sizeof` 与前缀 `Volatile/Unaligned/Tail/Tailcall/Readonly` 的 opcode 表（C# 参考 + `.co` 自举）、汇编器栈模型（C# + `.co`）与差分测试；`.co` 自举编译器真实发射非基元 `sizeof(struct)`。`typeof` **不做**真实发射（`.co` CodeGen 无 `GetTypeFromHandle`/`Object.GetType`/`Type.Name` BCL 注册，改动大且会破坏 `TypeofProbe` 折叠断言），仍保持编译期折叠为类型名字符串；`stackalloc`/`unsafe`/`fixed`/`volatile` 字段修饰/`ldobj` 等语言级语法本片不做。
- **opcode 表**：C# `IlOpCodeTable.cs` + `.co` `IlOpCodeTable.co` 同步新增 `Ldobj` 0x71、`Stobj` 0x81、`Cpobj` 0x70、`Ldtoken` 0xD0、`Sizeof` 0xFE1C、`Initblk` 0xFE18、`Cpblk` 0xFE17、`Localloc` 0xFE0F、`Ckfinite` 0xC3、`Volatile` 0xFE13、`Unaligned` 0xFE12、`Tailcall`/`Tail` 均 0xFE14（`Tail` 为 `Tailcall` 别名，CLR 名 `tail.`）、`Readonly` 0xFE1E；操作数类型分组：`Initblk/Cpblk/Localloc/Ckfinite/Volatile/Tailcall/Tail/Readonly`→InlineNone(0)、`Unaligned`→ShortInlineI(5)、`Ldobj/Stobj/Cpobj/Ldtoken/Sizeof`→InlineType(8)（`Ldtoken`/`Sizeof` 沿用既有 InlineType 约定）。
- **汇编器栈模型**：C# `IlAssembler.StackDelta` 新增 `Stobj`(0x81)/`Cpobj`(0x70)=-2、`Initblk`(0xFE18)/`Cpblk`(0xFE17)=-3、`ShortInlineI` 分支对 `0xFE12`(Unaligned) 特判 0；`.co` `IlAssembler.StackDelta` 新增 `Ldtoken`/`Sizeof`→+1 组、`Stobj`/`Cpobj`→-2、`Initblk`/`Cpblk`→-3（`Ldobj/Localloc/Ckfinite/各前缀` 落 default 0 已正确）。
- **`sizeof(struct)` 真实发射**：`Binder.co` sizeof 分支先查 `FindTypeRow(tname)` + `IsValueTypeClass(ti)`，命中返回 `new BoundTypeOperatorExpression(false, tname)`，否则回退 `SizeOfPrimitive(tname)` 折叠；`BoundTypeOperatorExpression.co` 增 `_typeName` 字段/构造参/`TypeName` 属性，`Type` 改按 `IsTypeOf` 返回 `"string"`/`"i32"`（原返回 `""`）；`IlEmitter.co` 新增 `TypeOperatorExpression` 分支发 `EmitOperand("Sizeof", 8, UserTypeDefToken(tname), -1)`（`isTypeOf==true` 时报 `_error`）；`InferTypeOfExpression`/`ExprTypeOf` 增 `TypeOperatorExpression`→`"i32"`。局部变量改名 `to`→`top`（`to` 为 `.co` 关键字 `ToKeyword`，首版编译失败）。
- **既有约定不改**：`Stind_I` 两表均 0x5A（与 `Mul` 冲突，CLR 实为 0xDF）保持不动；`.co` 独有 `Starg_S`(0x10) 未加入 C# 表、未纳入差分清单；`.co` `Starg`/`Starg_S`/`Stloc_S` 栈增量为 0（既有缺口，未改）。
- **验证**：手工探针 `p_sizeof.co`（`struct Point` + `sizeof(Point)==8`）编译 ok、运行 `EXIT=42`、ilverify `Verified`；lambda 探针回归 `run_all.ps1`（`p_thisnested`/`p_barecall_n`/`imm_f`/`imm_g`/`imm_plain`/`instmg*` 等通过，`imm_b` InvalidProgram、`imm_h`/`imm_h2` `Unresolved method: cc=0` 为已知形态②限制）；refresher bootstrap 首轮失败（643,584 vs 645,120 B）属正常，`Copy-Item` 后第二轮 `sha256_equal=True`、bootstrap=**645,120 B**；`tools\build-selfhost.ps1` 刷新 fixpoint 通过。全量 SelfHosting（`COCOA_FAST=1`，`-m:1 --disable-build-servers -p:UseSharedCompilation=false`）运行 1h39m：**295 passed / 9 skipped / 2 failed**，2 个失败均为预存 native B0（`BootstrapperSmokeTests.B0_BuildsAndPrintsTokensAndTree`、`BootstrapperInterpreterTests.B0_Run_Matches_CShaEvaluator`，均报 `src\Cocoa.Co\Cli\Main.co` 中 `'Path' is not a variable`，与基线一致；`FixpointProbe`/`IlAssemblerDifferentialTests`/`IlOpCodeTableDifferentialTests`/`SizeofProbe` 本轮通过）。C# `IlOpCodeTableTests`（含 `BlockAndPrefixOpcodes_MatchClrEncodings`、`TypeTokenOpcodes` 增 `Ldobj/Stobj/Cpobj`）定向过滤通过（断言由 `Assert.Equal` 改 `Assert.True`——xUnit 版本无 message 重载）。未触碰运行时/IDE/`Z:\Cocoa.Demos`、未改 C# 参考编译器语义。
- **已知限制更新**：opcode/前缀表与汇编器栈模型补齐、`sizeof(用户 struct)` 真实发射关闭；仍登记：① `typeof` 编译期折叠为类型名字符串（`.co` CodeGen 无 BCL 注册，未做真实 `Type` 发射）；② `Stind_I` 两表均为 0x5A（与 CLR 0xDF 不符，保持既有约定）；③ `.co` `Starg`/`Starg_S`/`Stloc_S` 栈增量为 0（既有缺口）；④ `.co` 独有 `Starg_S` 未纳入 C# 表/差分清单；⑤ `volatile` 字段修饰→`volatile.` 前缀、`stackalloc`→`localloc`、`Ldobj/Stobj/Cpobj/Initblk/Cpblk` 语言级语法与发射未做（本片仅 opcode 表/栈模型）。

## 未发布（2026-12-26）

### P2 第十九片：立即调用形嵌套 lambda `((x)=>expr)(args)` 顶层形态支持（解析器复合接收者调用 + 绑定器/降低器协同）✅
- **缺口**：`p_thisnested`（`(x)=>((y)=>this.v+y)(k)`）报 `Variable 'k' doesn't exist.`，`p_barecall_n`（`(x)=>((y)=>SF(y))(x)`）报 `Variable 'x' doesn't exist.`。根因：解析器 `ParsePostfixChain` 只处理 `.`/`[`/`++`/`--`，不处理 `(`，故 `(lambda)(args)` 被拆成「括号包裹 lambda」+「独立语句 `(args)`」，`(args)` 落到外层函数体作用域（`Nest` 只有参数 `k`，`x` 未知）；`(f)(1)`（f 为函数值变量）被 `IsCastStart`（`Look=Identifier、Look2=)`、Look3=表达式起始）误判为 cast `(CastExpression (f) (1))`，实测 `pf=1` 而非 42。C# 参考 `Parser.cs` `IsCastStart`/`ParseCastExpression` 同样有该歧义，属预存共享行为。
- **修复**：`Parser.co` `ParsePostfixChain` 在 `.`/`[` 分支后新增 `OpenParenthesisToken` 分支：接收者为复合节点（括号/this/new/字面量等，标识符/成员调用已由 `ParseIdentifierPostfix`/DotToken 分支消费）时构造 `CallExpression`（child0=接收者，随后 `(`、实参、`)`），`result = call` 继续后缀链。`Binder.co` `CallExpression` 绑定分支开头新增复合接收者提前路径：`node.Child(0)` 非 token 时 `CheckNode` 接收者与全部实参后 `return`（按名解析路径假定 child0 为 `IdentifierToken`，空名会报 `Function '' doesn't exist.`）。`PrepareLambdas` 阶段新增 `LowerImmediateLambdaCall`（**仅形态①**：lambda 体顶层即 `((lambda)(args))` 时，把内层 lambda 提为临时局部 `let __tmpN: fn:Ret:P1... = <lambda>`，调用改为 `__tmpN(args)`，体改为块体 `{ let ...; return __tmpN(args) }`；内层形参须已标注类型，无类型形参返回 null 交由后续诊断；返回类型由 `InferAstExprType` 推断、失败回落 i32）与 `_lambdaTempCounter` 字段（`Binder.Create` 初始化）。调用点在目标 `fn:` 回填之后、捕获检测之前（引入的临时局部可被捕获，`__tmpN(args)` 为标识符调用走既有路径）。
- **验证**：独立探针（bootstrap CLI 编译运行 + `ilverify` 零错误）：`p_thisnested`=`tn=42`（此前 `Variable 'k' doesn't exist.`）、`p_barecall_n`=`bn=2`（此前 `Variable 'x' doesn't exist.`）；边界探针 `imm_f`=`immf=42`（多参 `(x: i32, y: i32) => x + y` 立即调用）、`imm_g`=`immg=42`（void 立即调用 `(x: i32) => Note(x)`，`retTy` 由 `InferAstExprType` 得 `void`）。既有全部探针复跑与基线一致（含 `p_barecall`=`bc=42`、`p_barecall2`=`bs=43/bss=2`、`p_barecall_s`=`bss=2`、`p_thisnested2`=`tn2=42`、`p_nested`/`p_nested2`、`p_ov*`、`p_fncap*` 等）；`p_fncap6`（`Cannot assign 'fn:i32:i32' to 'i32'.`）、`p_carg1`（ilverify 4 错但运行 `calltyped=42/calluntyped=42/calluntyped2=42/compose=41`）、`imm_b`（无类型块体 lambda InvalidProgram）在 HEAD bootstrap 复现相同结果，均为**既有**失败。`tools\build-selfhost.ps1` 刷新 fixpoint：bootstrap=out=**643,584 B**、`sha256_equal=True`。C# 前端 `ComputedPropertyProbe` 5 passed + `SelfHostCliProbe` 1 passed（修正 `let fdesc` 重赋值 → `var fdesc`，C# 前端把 `let` 赋值视为只读）。未触碰运行时/IDE/`Z:\Cocoa.Demos`、未改 C# 参考编译器。
- **已知限制更新**：立即调用形嵌套 lambda 的**顶层形态**关闭（`(lambda)(args)` 位于 lambda 体顶层）；仍登记：① 块体/嵌套表达式中的立即调用（形态②，`imm_h`/`imm_h2`/`p_imm1` 报 `Unresolved method: cc=0`）——发射器 `CallExpression` 仍假定 child0 为标识符，不认复合接收者；且无类型块体 lambda 有既有 invalid-IL 缺陷（`imm_b`，HEAD 同样 InvalidProgram）；② `(f)(1)`（f 为函数值变量）仍被 `IsCastStart` 误判为 cast（`p_parencall`=`pf=1`），C# 参考 `Parser.cs` `IsCastStart` 同样有该歧义；③ `fn:` 转换规则（`TypeRules.co`）未补；④ 嵌套 `fn:` 形参类型在 `FnParamTypesOf`/`FnParamTypeAt` 按 `:` 扁平拆分暂不适用；⑤ 方法组推断绑定侧 `FindClassMethodFnIndex` 仍取首个同名（仅无显式目标类型的歧义场景）。另：**无类型 lambda 作为调用实参**（`Apply((x)=>x+1, 41)`）经 `p_carg1` 证实已通（`calluntyped=42`），从限制清单移除（实为第十七片形参回填关闭）。

- **缺口**：类内 lambda 裸调用 `(k: i32) => GetV() + k` 报 `ERR:[cfn=-1:m=-1:fld=?] Unresolved method: GetV cc=0`。根因：`PrepareLambdas` 把 lambda 体移入合成 `__lambda_N`/`__Env_N` 方法后，绑定阶段「当前类」变为合成类/`__Env`，裸 `CallExpression(IdentifierToken name)` 不再按外层类方法解析（方法体外裸调用本可解析，仅 lambda 移体后失效）；且 lambda 体本身就是裸调用（`(x) => SF(x)`）时，`RewriteBareCalls` 只遍历子节点，根节点不被改写。
- **修复**：`Binder.co` `PrepareLambdas` 阶段新增 `ClassMethodFromAst`（遍历 `_root` 直读类 `FunctionDeclaration`，`_classMethod*` 表在该阶段未填充）与 `MakeMemberCallFromBare`（裸 `CallExpression` 首子为 `IdentifierToken` 且命中外层类方法 → 构造 `MemberCallExpression`：实例方法 `this.GetV()`、静态方法 `ClassName.GetV()`；静态方法内裸调用实例方法非法留给绑定诊断）；`RewriteBareCalls` 改为「先 `MakeMemberCallFromBare` 判子节点，命中则 `SetChild` 替换并递归，否则原样递归」，并把 lambda 体索引 `bodyIdx` 记录，`bodyNode` 本身为裸调用时先在父节点内替换再递归（覆盖 `(x)=>SF(x)` 根裸调用）。
- **验证**：独立探针（bootstrap CLI 编译运行 + `ilverify` 零错误）：`p_barecall`=`bc=42`（此前 `Unresolved method: GetV`）；边界探针 `p_barecall2`=`bs=43`（实例方法内裸静态+裸实例调用）/`bss=2`（静态方法内裸静态调用）/`btop=42`（顶层函数裸调用不受影响）；`p_barecall_s`=`bss=2`（根裸调用）；既有 33 探针全部复跑与基线一致。`tools\build-selfhost.ps1` 刷新 fixpoint：bootstrap=out=**641,536 B**、`sha256_equal=True`。`ComputedPropertyProbe` 5 passed、`SelfHostCliProbe` 1 passed（新增 `bare=43` 断言：`BareC.RunBare` 内 lambda 裸调用 `GV`/`SV` → `this.GV`/`BareC.SV`）。全量 SelfHosting（`COCOA_FAST=1`，`-m:1 --disable-build-servers -p:UseSharedCompilation=false`）运行 50m25s：**294 passed / 9 skipped / 2 failed**，2 个失败均为预存 native B0（`BootstrapperSmokeTests.B0_BuildsAndPrintsTokensAndTree`、`BootstrapperInterpreterTests.B0_Run_Matches_CShaEvaluator`，均报 `src\Cocoa.Co\Cli\Main.co` 中 `'Path' is not a variable`，与基线一致；`FixpointProbe` 本轮通过）。未触碰运行时/IDE/`Z:\Cocoa.Demos`、未改 C# 参考编译器。
- **已知限制更新**：lambda 内裸外层方法调用关闭（实例/静态/根裸调用/嵌套 lambda 体内的裸静态调用）；仍登记：① 无类型 lambda 作为调用实参无目标注入；② 立即调用形嵌套 lambda `((x)=>...)(k)`（`p_thisnested` 报 `Variable 'k' doesn't exist.`，根因是解析器把 `(lambda)(args)` 拆成「括号包裹 lambda」+「独立语句 `(args)`」，且 `(f)(1)` 被 `IsCastStart` 误判为 cast——属解析器级 cast/调用歧义，非本片目标）；③ `fn:` 转换规则（`TypeRules.co`）未补；④ 嵌套 `fn:` 形参类型在 `FnParamTypesOf`/`FnParamTypeAt` 按 `:` 扁平拆分暂不适用。

### P2 第十七片：无类型 lambda 形参 `(x) => ...` 按目标 `fn:` 类型回填 ✅
- **缺口**：`let f: (i32) -> i32 = (x) => x + 41` 报 `L4:C31 unexpected token FatArrowToken "=>"`。根因：`Parser.co` `ParseParenthesizedOrLambda` 的 lambda 门禁只识别 `()`（空参）与 `标识符 :`（类型标注参数），未识别 `(x) =>`；`ParseLambda` 的 `ParseParameter` 已能解析无类型形参，但门禁不路由导致括号按 `ParenthesizedExpression` 解析后 `=>` 落成独立语句。`PrepareLambdas` 对无类型形参的 `ParameterType` 返回 `"?"`，合成的 `__lambda_N`/`__Env_N` 方法签名也会缺形参类型。C# 参考解析器同样在 `Parser.cs` 报「lambda 参数须显式标注类型」诊断（绑定层 `BindLambdaExpression` 已按 `expectedType` 推导形参类型）。
- **修复**：`Parser.co` `ParseParenthesizedOrLambda` 泛型括号路径收集首表达式 + 逗号分隔段（`parts`/`seps`），`Match("CloseParenthesisToken")` 后若 `_cur` 为 `FatArrowToken` 且括号内全为 `NameExpression`（标识符）则重释为 `LambdaExpression`（形参节点无类型子句；`_cur` 判定而非 `LookKindName`，因 `Match` 已推进到 `=>`）；非 lambda 时保留 `ParenthesizedExpression`/`TupleExpression` 原形。`Binder.co` `PrepareLambdas` 在 `targetFnDesc` 存在时对 `ParameterType` 为 `"?"`/空 的形参按 `FnParamTypeAt(targetFnDesc, i)` 回填类型并给 `Parameter` 节点追加 `MakeTypeClauseFromDesc`（使合成的 `__lambda_N`/`__Env_N` 方法签名具真实形参类型）。C# 参考同步：`Parser.cs` 移除隐式形参的诊断（保留 `sawImplicit` 与缺省类型构造，`hasExplicitParameterTypes=false`），`LambdaSyntaxTests.Co_Lambda_ImplicitParameter_Parses`、`LambdaBindingTests.Binder_Lambda_MixedImplicitExplicit_Diagnosed`（混用仍报「全部显式标注或全部隐式」）更新断言。
- **验证**：独立探针（bootstrap CLI 编译运行 + `ilverify` 零错误）：`p_untypedparam`=`up=42`（此前 `unexpected token FatArrowToken`）；边界探针 `p_untyped2`=`up2=42`（多参）/`upv=42`（void 目标 `Action\`1`）/`upcap=42`（捕获外层局部）/`upblk=42`（块体）/`upfld=42`（无类型 lambda 赋函数值字段）/`upthis=42`（类内 `this` 捕获）；既有 31 探针全部复跑与基线一致。`tools\build-selfhost.ps1` 刷新 fixpoint：bootstrap=out=**640,000 B**、`sha256_equal=True`。`ComputedPropertyProbe` 5 passed、`SelfHostCliProbe` 1 passed（新增 `untyped=42`/`untyped2=42`/`untypedv=42` 断言）；C# 参考 `Cocoa.Tests.CodeAnalysis` Lambda 定向 **80 passed**（含更新后的隐式形参/混用测试），全量 CodeAnalysis **2140 passed / 1 failed**（`UiCoreTests.RenderBackend_Contract_Evaluator`，与既有基线一致）。全量 SelfHosting（`COCOA_FAST=1`，`-m:1 --disable-build-servers -p:UseSharedCompilation=false`）运行 59m48s：**293 passed / 9 skipped / 3 failed**；3 个失败中 2 个为预存 native B0（`BootstrapperSmokeTests.B0_BuildsAndPrintsTokensAndTree`、`BootstrapperInterpreterTests.B0_Run_Matches_CShaEvaluator`，均报 `src\Cocoa.Co\Cli\Main.co` 中 `'Path' is not a variable`，与基线一致），第 3 个为 `FixpointProbe.Run` 的 `B1.final.dll` 顺序门禁失败（xUnit 本轮先跑 `FixpointProbe` 后跑 `RebuildB1Probe`；末尾 `RebuildB1Probe` 已用当前源码刷新 `B1.final.dll`，随后单独复跑 `FixpointProbe` **1 passed / 0 failed**；有效基线 294 通过/9 跳过/2 预存失败）。未触碰运行时/IDE/`Z:\Cocoa.Demos`。
- **已知限制更新**：无类型 lambda 形参在目标 `fn:` 上下文（变量声明/字段赋值）回填关闭；仍登记：① 无类型 lambda 作为调用实参无目标注入（`PrepareLambdas` 阶段函数符号未注册，`p_ov3` 的 `Apply(ov.F)` 是方法组不受影响，但 `Apply((x)=>x+1, 41)` 暂不支持）；② 立即调用形嵌套 lambda `((x)=>...)(k)` 的 `this` 捕获（`p_thisnested`）；③ 裸外层方法调用（`p_barecall`）；④ `fn:` 转换规则（`TypeRules.co`）未补；⑤ 嵌套 `fn:` 形参类型在 `FnParamTypesOf`/`FnParamTypeAt` 按 `:` 扁平拆分暂不适用。

### P2 第十六片：重载方法组按目标 `fn:` 类型决议（实例/静态/类内裸名/顶层函数 + 字段赋值上下文）✅
- **缺口**：`let f: (i32)->i32 = m.F; let g: (i32,i32)->i32 = m.F`（`F` 有两个重载）输出 `ov=2,23`（期望 `2,42`），且 `ilverify` 报 `DelegateCtor: Unrecognized arguments for delegate .ctor`。根因：`IlEmitter.co` `MemberAccessExpression` 的实例/静态方法组分支只用裸键 `owner.name`（`ClassMethodToken`/`ClassStaticToken` 线性命中首个同名方法），未按目标 `_currentFuncValueDesc` 的 `fn:` 参数签名选择已有签名键 `owner.name(t1,t2)`；类内裸方法组（`CurClassMethodIndex`）与顶层函数方法组（`MethodIndex`）同样取首个同名声明。
- **修复**：`IlEmitter.co` 新增 `FnParamTypesOf`（复用 `SplitFnParams` 解析 `fn:Ret:P1:P2...` 参数段）与 `MethodGroupSigKey`（按目标描述符构造 `owner.name(p1,p2)` 签名键）；`MemberAccessExpression` 实例方法组在 `ClassMethodToken(签名键) >= 0` 时改用签名键，否则回退裸键，无目标上下文的 fn 描述符推导也改按选中键（`ClassMethodType`/`CallParamCountAt`/`CallParamTypeAt`）；静态方法组对称使用 `ClassStaticToken(签名键)` 与 `ClassStaticMethodType(msKey)`；`CallExpression` 的同类裸方法组优先 `CurClassMethodIndexBySignature(name, arity, ptypes)`（失败回退 `CurClassMethodIndex`），顶层函数方法组优先 `MethodIndexBySignature`（失败回退 `MethodIndex`）。`EmitExpressionAs` 在 `targetType` 为 `fn:` 时统一保存/注入/恢复 `_currentFuncValueDesc`（覆盖变量声明、返回、字段/属性赋值等上下文；关闭 `b.g = m.F` 重载方法组赋函数值字段）。
- **验证**：独立探针（bootstrap CLI 编译运行 + `ilverify` 零错误）：`p_overload`=`ov=2,42`（此前 `2,23` + DelegateCtor 错误）；边界探针 `p_ov2`=`ov2=2,42`（跨类静态重载）、`p_ov3`=`ov3=44`/`ov4=2,42`/`ov5=42`（类内裸重载/顶层重载/方法组作调用实参）、`p_ov4`=`ov6=42`（重载方法组赋函数值字段）；既有 18 探针复跑与基线一致（p_fldcall* / this* / capture3/5 / p_fncapture / p_nested / p_retcap / p_methparam / p_inherit / instmg1 / staticmg1）。`tools\build-selfhost.ps1` 刷新 fixpoint：bootstrap=out=**638,976 B**、`sha256_equal=True`。`ComputedPropertyProbe` 5 passed、`SelfHostCliProbe` 1 passed（新增 `ov=2,42`/`ovs=2,42`/`ovbare=44`/`ontop=2,42`/`ovarg=42`/`ovfld=42` 断言，`Ov`/`OvS` 类与顶层重载 `On`）。全量 SelfHosting（`COCOA_FAST=1`，`-m:1 --disable-build-servers -p:UseSharedCompilation=false`）运行 49m10s：**294 passed / 9 skipped / 2 failed**，2 个失败均为预存 native B0（`BootstrapperSmokeTests.B0_BuildsAndPrintsTokensAndTree`、`BootstrapperInterpreterTests.B0_Run_Matches_CShaEvaluator`，均报 `src\Cocoa.Co\Cli\Main.co` 中 `'Path' is not a variable`，与基线一致；`FixpointProbe` 本轮通过）。未触碰运行时/IDE/`Z:\Cocoa.Demos`、未改 C# 参考编译器。
- **已知限制更新**：重载方法组按目标 `fn:` 类型决议关闭（含实例/静态/类内裸名/顶层函数与字段赋值上下文）；仍登记：① 无类型 lambda 形参 `(x)=>...`（需目标 `fn:` 类型回填，`p_untypedparam` 报 `unexpected token FatArrowToken`）；② 立即调用形嵌套 lambda `((x)=>...)(k)` 的 `this` 捕获（`p_thisnested` 报 `Variable 'k' doesn't exist.`，块体/赋值形嵌套 lambda 已通）；③ 裸外层方法调用（lambda 内 `Foo(x)` 非 `this.` 限定，`p_barecall` 报 `Unresolved method`）；④ `fn:` 转换规则（`TypeRules.co`）未补；⑤ 高阶函数类型参数（`fn:` 作为另一个 `fn:` 的形参）在 `FnParamTypesOf` 按 `:` 扁平拆分，嵌套描述符暂不适用。

### P2 第十五片：成员式函数值字段调用（this.g(k) / b.g(k)）+ 字段赋值处 lambda 目标 fn: 类型注入 ✅
- **缺口**：类内 `this.g(k)` 报 `ERR:[cfn=0:m=1:fld=g,] Unresolved bcl member: Box.g tk=ThisExpression`，跨对象 `b.g(1)` 报 `Unresolved bcl member: b.g tk=VariableExpression`（仅裸名 `g(k)` 已通）。根因：IlEmitter `MemberCallExpression` 只查实例方法/BCL，不认 receiver 的 `fn:` 类型字段；`ExprTypeOf` 的 `MemberCallExpression` 返回类型推断同样缺 `fn:` 字段路径（`b.g(1).ToString()` 因此不 box → ilverify `StackUnexpected` found Int32 expected ref object）。
- **修复**：`IlEmitter.co` `MemberCallExpression` 兜底前新增「函数值字段调用」路径：`GlobalFieldTypeOf(owner+"."+member)`（回退 `CurFieldTypeOf`）为 `fn:` 时发射 receiver + `ldfld`/`ldsfld` + `callvirt Invoke`（delta 按返回 void/值计）；`ExprTypeOf` 的 `MemberCallExpression` 分支同样先查 `fn:` 字段并返回 `FnReturnTypeOf`（关闭 `.ToString()` 不 box）。`Binder.co` 新增 `ClassFieldTypeFromAst`（PrepareLambdas 阶段 `_classField*` 表未填充，遍历 `_root` 直读类字段子句）与 `PrepareLambdas` 的 `AssignmentExpression` 分支：左侧 `MemberAccessExpression` 的字段类型若为 `fn:` 作为右侧 lambda 目标描述符（关闭 `b.g = (x)=>Console.WriteLine(...)` void 字段赋 `Action\`1` lambda，此前错配 `Func\`2` 导致 ilverify `ReturnMissing`/`StackUnexpected`）。注意 `fvFieldDesc` 用 `var`（C# 前端把 `let` 赋值视为只读，`ComputedPropertyProbe` 校验 `.co` 语料）。
- **验证**：独立探针（bootstrap CLI 编译运行 + `ilverify` 零错误）：`p_fldcall2`=`box=42`（类内 `this.g(k)`）、`p_fldcall3`=`box=42`（跨对象 `b.g(1)`，含 `.ToString()` 链）、`p_fldcall5`=`bc=42`（跨对象类内 `b.g(1)`，receiver 为方法形参）、`p_fldcall4`=`gv=42`（void 字段赋值 lambda + `this.hv(k)`）；既有 23 个探针全部复跑与基线一致（含裸名 `p_fldcall`=`box=42`、`p_thisfield`/`p_barefield`/`p_thiscall`/`p_thisnested2` 与 capture3/5、p_fncapture、p_nested、p_retcap、p_methparam、p_inherit、instmg1、staticmg1）。`tools\build-selfhost.ps1` 刷新 fixpoint：bootstrap=out=**637,952 B**、`sha256_equal=True`（`let`→`var` 语义等价，产物不变）。`ComputedPropertyProbe` 5 passed（修正 C# 前端只读限制），`SelfHostCliProbe` 1 passed（新增 `membox=42`/`membox2=42`/`membox3=42`/`memboxv=42` 断言，`FnBox` 类）。全量 SelfHosting（`COCOA_FAST=1`，`-m:1 --disable-build-servers -p:UseSharedCompilation=false`）运行 56m43s：**293 passed / 9 skipped / 3 failed**；3 个失败中 2 个为预存 native B0 失败（`BootstrapperSmokeTests.B0_BuildsAndPrintsTokensAndTree`、`BootstrapperInterpreterTests.B0_Run_Matches_CShaEvaluator`，均报 `src\Cocoa.Co\Cli\Main.co` 中 `'Path' is not a variable`，与基线一致），第 3 个为 `FixpointProbe.Run` 的 `B1.final.dll` 顺序门禁失败（xUnit 本轮先跑 `FixpointProbe` 后跑 `RebuildB1Probe`；本轮末尾 `RebuildB1Probe` 已用当前源码刷新 `B1.final.dll`，随后单独复跑 `FixpointProbe` **1 passed / 0 failed**；有效基线 294 通过/9 跳过/2 预存失败）。未触碰运行时/IDE/`Z:\Cocoa.Demos`、未改 C# 参考编译器。
- **已知限制更新**：成员式函数值字段调用（`this.g(k)`/`b.g(k)`）与字段赋值处 void lambda 目标类型注入关闭；仍登记：① 无类型 lambda 形参 `(x)=>...` 解析器不支持（需目标 `fn:` 类型回填，`p_untypedparam` 报 `unexpected token FatArrowToken`）；② 重载方法组未按目标 `fn:` 类型决议（`p_overload` 仍 `ov=2,23` 而非 `2,42`）；③ 立即调用形嵌套 lambda `((x)=>...)(k)` 的 `this` 捕获（`p_thisnested` 报 `Variable 'k' doesn't exist.`，块体/赋值形嵌套 lambda 已通）；④ 裸外层方法调用（lambda 内 `Foo(x)` 非 `this.` 限定，`p_barecall` 报 `Unresolved method`）；⑤ `fn:` 转换规则（`TypeRules.co`）未补。

## 未发布（2026-12-25）

### P2 第十四片：lambda 内 this 与外层实例成员捕获（this.字段/this.方法/裸外层字段 → __this 捕获）✅
- **缺口**：实例方法内的 lambda 引用外层类实例成员全部失败——`p_thisfield`（`(k:i32)=>this.v+k`）报 `ERR:[cfn=-1:m=-1:fld=?] Unknown member owner`，`p_barefield`（`(k:i32)=>v+k`）报 `Variable 'v' doesn't exist.`。根因：`PrepareLambdas` 未跟踪 lambda 所在类名与实例方法上下文，lambda 移入合成环境类后 `this` 指向 env 实例（env 类无外层类字段），裸外层字段名也不在 lambda 作用域内，无法捕获。
- **修复**：`Binder.co` 新增 `_lambdaClass`/`_lambdaClassNode`/`_lambdaInStatic` 成员（`Binder.Create` 工厂初始化）；`PrepareLambdas` 新增 `ClassDeclaration` 分支（进入类记录类名/类声明节点，退出恢复），`FunctionDeclaration` 分支设置/恢复 `_lambdaInStatic = MethodIsStatic(node)`，并把当前类实例字段名/类型经新增 `ScanClassInstanceFields`（直读 ClassDeclaration AST，因 `_classField*` 表在 `WalkTopMembers` 之后才填充）作为可捕获名注入 lambda 作用域（值快照捕获，关闭 `p_barefield`）。lambda 分支：若在类实例方法内且体含 `ThisExpression`（新增 `SubtreeUsesThis`），捕获 `__this`（类型=外层类名）并用新增 `RewriteThisToVar` 把体内 `this` 改写为 `__this`（`NameExpression`），嵌套 lambda 作用域同时注入 `__this`（类型=外层类名）供传播。`IlEmitter.co` `ClosureExpression` 捕获发射对 `__this` 特判：当前作用域已有 `__this` 局部/字段（外层已捕获的嵌套场景）→ 按普通 `VariableExpression` 发射（env 类字段读）；否则发射 `ldarg.0`（lambda 直接在外层类实例方法内创建，this 指针）。
- **验证**：独立探针（bootstrap CLI 编译运行 + `ilverify` 零错误）：`p_thisfield`=`thisf=42`、`p_barefield`=`baref=42`、`p_thiscall`=`tc=42`（lambda 内 `this.GetV()` 方法调用）、`p_thisnested2`=`tn2=42`（块体嵌套 lambda 传播 `__this`）；既有 16 个探针全部复跑与基线一致（`capture3`=`objcap=8`、`capture5`=`arrcap=7`、`p_fncapture`=`fncap=41`、`p_fnparamcap`=`paramcap=56`、`p_nested`=`nest=42`、`p_nested2`=`nest2=42`、`p_retcap`=`retcap=42`、`p_methparam`=`methparam=42`、`p_fldcall`=`box=42`、`p_inherit`=`inh=42`、`p_dummy`=`dummy=42`、`instmg1`=`instmg=36`、`instmg2`=`ung=36`、`staticmg1`=`smg=36`；`p_overload` 仍 `ov=2,23` 属已知未修复）。`tools\build-selfhost.ps1` 刷新 fixpoint：bootstrap=out=**635,904 B**、`sha256_equal=True`。`SelfHostCliProbe`+`ComputedPropertyProbe` 通过（6 passed），`SelfHostCliProbe` 新增 `thisf=42`/`baref=42`/`thiscall=42`/`thisnest=42` 断言（`ThisCap` 类）；`RunDotnet` 子进程等待超时由 60s 放宽到 120s（dump 大 `System.Core.coa` 输出 ~303K 字符实测 ~52-57s，60s 余量不足曾致 Kill 后 `ExitCode=-1` 假失败）。未触碰运行时/IDE/`Z:\Cocoa.Demos`、未改 C# 参考编译器。
- **已知限制更新**：lambda 内 `this` 与外层实例成员捕获（`this.字段`/`this.方法`/裸外层字段）关闭；仍登记：① 无类型 lambda 形参 `(x)=>...` 解析器不支持（需目标 `fn:` 类型回填，`p_untypedparam` 报 `unexpected token FatArrowToken`）；② 重载方法组未按目标 `fn:` 类型决议（`p_overload` 仍 `ov=2,23` 而非 `2,42`）；③ 成员式函数值字段调用 `this.g(k)`/`b.g(k)` 未支持（`p_fldcall2`/`p_fldcall3` 报 `Unresolved bcl member`，仅裸名 `g(k)` 关闭）；④ 立即调用形嵌套 lambda `((x)=>...)(k)` 的 `this` 捕获（`p_thisnested` 报 `Variable 'k' doesn't exist.`，块体/赋值形嵌套 lambda 已通）；⑤ 裸外层方法调用（lambda 内 `Foo(x)` 非 `this.` 限定）暂未支持（本轮只关闭 `this.` 限定与裸字段）；⑥ `fn:` 转换规则（`TypeRules.co`）未补。

### P2 第十三片：lambda 闭包捕获与函数值字段调用（对象/数组/嵌套/形参捕获 + g(k) 环境字段调用）✅
- **缺口**：① 对象捕获 `let h = new Holder(); let f: (i32)->i32 = (k) => GetN(h) + k` 报 `Argument 1 of 'GetN': cannot pass 'i32' to 'Holder'.`；数组捕获 `let arr = new i32[3]; arr[0]=5; (k)=>arr[0]+k` 编译通过但运行期 `InvalidProgramException`。根因：`InferAstExprType` 未处理 `ObjectCreationExpression`/`ArrayCreationExpression`/`LambdaExpression`，一律落默认 `i32` → 环境类捕获字段与 ctor 形参被声明成 `i32`。② 捕获函数值局部变量并调用 `let g: (i32)->i32 = ...; let f: (i32)->i32 = (k) => g(k) + 1` 报 `Function 'g' doesn't exist.`。根因两层：`SubtreeUsesName` 只识别 `NameExpression`，不识别 `CallExpression` 首子的裸 `IdentifierToken` 被调名，捕获列表为空；即便捕获后，`IlEmitter` 的间接调用只查 `VarTypeOf`（local/param），不认当前类字段（含环境类捕获字段），且绑定期 `CheckNode` 对字段函数的判定依赖 `_currentClass`，非捕获路径也无法进入。③ 嵌套 lambda `let a=40; let f=(k)=>{ let g=(j)=>a+k+j; return g(1) }` 报 `Variable 'k' doesn't exist.`。根因：`PrepareLambdas` 递归 lambda 体仍传外层 `outerLocals`，未把本 lambda 形参和体内局部加入作用域；`CollectLocalNames` 又跨越 `LambdaExpression` 把内层局部误收进外层函数作用域；无类型声明 `let g = (j)=>...` 的局部类型也因 `InferAstExprType` 不认 lambda 而错为 `i32`。④ lambda 无法捕获外层函数/方法的形参（`CollectLocalNames` 只收 `VariableDeclaration`，不含 `Parameter`）。
- **修复**：`Binder.co` 的 `InferAstExprType` 新增 `ObjectCreationExpression`（类名/泛型 mangled 名）、`ArrayCreationExpression`（`T[]`）、`LambdaExpression`（按 `ParameterType` 与体表达式推断拼 `fn:Ret:P1...`，形参/返回类型未知时返回 `?`）；`CollectLocalNames` 在 `LambdaExpression` 处停止（不跨 lambda 作用域）；`PrepareLambdas` 的 `FunctionDeclaration` 分支先登记显式 `Parameter`（名/类型）再收局部，lambda 分支处理完后为嵌套 lambda 构建“外层作用域 + 本 lambda 形参（同名时覆盖类型）+ 本 lambda 体局部（跳过嵌套 lambda）”的作用域并递归遍历，同时对已生成（已有 `name` token）的 lambda 加幂等守卫，避免合成环境类/顶层函数追加回 `_root` 后被重复展开；lambda 返回类型子句改由 `MakeTypeClauseFromDesc` 构造（支持 `fn:`/数组/类名）。`SubtreeUsesName` 新增识别 `CallExpression` 首子的裸 token 被调名。`IlEmitter.co` 的 `CallExpression` 先取 `callHeadType = VarTypeOf(name)`，为空则回退 `CurFieldTypeOf(name)`；间接调用 receiver 在 local/param 未命中时继续查当前类字段（包含环境类捕获字段）：实例字段发 `Ldarg 0 + Ldfld`，静态字段发 `Ldsfld`；`callvirt Func`N/Action`N::Invoke` 分支复用同一 `callHeadType`。
- **验证**：独立探针（bootstrap CLI 编译运行 + `ilverify` 零错误）：`capture3`=`objcap=8`、`capture3b`=`objcap=8`、`capture5`=`arrcap=7`（此前 InvalidProgram 修复后通过）、`p_fncapture`=`fncap=41`、`p_fncap2`=`fncap=42`、`p_fncap4`=`fncap=42`、`p_fncap5`=`fncap=42`、`p_fnparamcap`=`paramcap=56`、`p_nested`=`nest=42`、`p_nested2`=`nest2=42`、`p_retcap`=`retcap=42`、`p_methparam`=`methparam=42`、`p_fldcall`=`box=42`（类内裸字段函数值调用）；既有 24 个探针全部复跑通过（含 `capture1`/`capture2`/`capture4`/`capture6`/`instmg*`/`staticmg1`/`void*`），`p_inherit` 简单继承方法组=`inh=42` 复跑通过。`tools\build-selfhost.ps1` 刷新 fixpoint：bootstrap=out=**633,344 B**、`sha256_equal=True`。`SelfHostCliProbe`+`ComputedPropertyProbe` 通过（6 passed），`SelfHostCliProbe` 新增 `objcap=8`/`arrcap=7`/`fncap=41`/`nest=42`/`mk=42`（返回捕获外层函数形参的闭包）/`mparam=42`（类方法内 lambda 捕获方法形参）断言。全量 SelfHosting（`COCOA_FAST=1`，`-m:1 --disable-build-servers -p:UseSharedCompilation=false`）运行 49m42s：**293 passed / 9 skipped / 3 failed**；3 个失败中 2 个为预存 native B0 失败（`BootstrapperSmokeTests.B0_BuildsAndPrintsTokensAndTree`、`BootstrapperInterpreterTests.B0_Run_Matches_CShaEvaluator`，均报 `src\Cocoa.Co\Cli\Main.co` 中 `'Path' is not a variable`，与基线一致），第 3 个为 `FixpointProbe.Run` 的 `B1.final.dll is older than the compiler sources` 顺序门禁失败（xUnit 本轮先跑 `FixpointProbe` 后跑 `RebuildB1Probe`；本轮末尾 `RebuildB1Probe` 已用当前源码刷新 `B1.final.dll` = 565,248 B，随后单独复跑 `FixpointProbe` **1 passed / 0 failed**；有效基线 294 通过/9 跳过/2 预存失败）。未触碰运行时/IDE/`Z:\Cocoa.Demos`、未改 C# 参考编译器。
- **已知限制更新**：关闭对象/数组/嵌套 lambda/外层函数及方法形参捕获，关闭函数值字段（含闭包环境字段）经裸名间接调用 `g(k)`。仍登记：① lambda 内 `this` 与外层实例成员裸引用捕获未支持（`p_thisfield` 报 `Unknown member owner`、`p_barefield` 报 `Variable 'v' doesn't exist`）；② 无类型 lambda 形参 `(x) => ...` 解析器不支持（需目标 `fn:` 类型回填；`p_untypedparam` 报 `unexpected token FatArrowToken`）；③ 重载方法组未按目标 `fn:` 类型决议（`p_overload` 仍输出 `ov=2,23` 而非期望 `2,42`）；④ 成员式函数值字段调用 `this.g(k)`/`b.g(k)` 仍未支持（`p_fldcall2`/`p_fldcall3` 报 `Unresolved bcl member`，仅裸名 `g(k)` 路径关闭）；⑤ `fn:` 转换规则（`TypeRules.co`）未补。另更正第十二片“基类继承实例方法组经派生类接收者未支持”的表述：简单 `Derived extends Base` + `d.Twice` 探针已通过（`inh=42`），复杂继承/重写场景仍待补回归。

### P2 第十二片：实例方法组与跨类静态方法组（c.Square / MathX.Square → 委托 target）✅
- **缺口**：`let f: (i32)->i32 = c.Square` 报 `Unresolved field: Calc.Square`，`MathX.Square` 同样报错。根因：Binder 的成员访问只识别字段/属性，不识别方法组；`InferTypeOfExpression` 对 `c.Square` 返回 `?`（无类型声明 `let f = c.Square` 无法推断 `fn:` 类型），且 `_hasFunctionValue` 未置位；IlEmitter `MemberAccessExpression` 找不到字段即失败。
- **修复**：`Binder.co` 新增 `FnDescOfFunction(index)`（由 `_functions` 签名构造函数描述符 `fn:Ret:P1...`，跳过首参 `this`）；`InferTypeOfExpression` 的 `MemberAccessExpression` 分支（`MemberOwnerTypeOf` 得 owner）与 `ThisExpression` 分支在字段/属性之后用 `FindClassMethodFnIndex` 识别方法组，返回描述符并置 `_hasFunctionValue = true`、`NoteFunctionType(mgDesc)`（无类型声明经 `LocalTypeOfDeclaration` 得 `fn:` 类型）。`IlEmitter.co` `MemberAccessExpression` 在字段/属性 getter 均未命中时：`ClassMethodToken(owner + "." + name)` 命中实例方法 → 非值类型接收者 `EmitExpression(Child(0))` + `ldftn` + `newobj FuncCtorForDesc(fdesc)`（委托 target = 接收者，捕获 `this`/`c`/`new Calc()`）；`ClassStaticToken(owner + "." + name)` 命中跨类静态方法 → `ldnull` + `ldftn` + `newobj`。`fdesc` 优先 `_currentFuncValueDesc`（声明/实参上下文注入），否则由 `ClassMethodType`/`ClassStaticMethodType` + `CallParamTypeAt`/`CallParamCountAt` 从方法签名推导（void → `Action`N`，非 void → `Func`N`）。
- **验证**：独立探针（bootstrap CLI 编译运行 + `ilverify` 零错误）：`instmg1`=`instmg=36`；`instmg2`=`ung=36 arg=25 two=42 show=42 self=49 new=16`（显式类型声明/无类型推断/调用实参/两参 `Func`3`/void `Action`1`/类内 `this.Square`/`new Calc().Square` 接收者）；`staticmg1`=`smg=36 smg2=42 say=42`（跨类静态方法组，分别显式声明、无类型声明、void）；既有 17 探针全部复跑通过（共 20）。`tools\build-selfhost.ps1` 刷新 fixpoint：bootstrap=out=**630,784 B**、`sha256_equal=True`；`SelfHostCliProbe`+`ComputedPropertyProbe` 通过（6 passed），`SelfHostCliProbe` 新增 `img=36`/`img2=49`/`imarg=25`/`img3=42`/`show=42`/`smg=27` 断言。全量 SelfHosting（`COCOA_FAST=1`）**294 通过/9 跳过/2 预存失败**（`BootstrapperSmokeTests.B0_BuildsAndPrintsTokensAndTree` 与 `BootstrapperInterpreterTests.B0_Run_Matches_CShaEvaluator` 的 native 版，均报 `src\Cocoa.Co\Cli\Main.co` 中 `'Path' is not a variable`，与既有基线一致，非本片引入；52m59s）。未触碰运行时/IDE/`Z:\Cocoa.Demos`、未改 C# 参考编译器（CodeAnalysis 未重跑，沿用基线 2140 通过/1 预存失败）。
- **已知限制更新**：实例方法组（引用类接收者）与跨类静态方法组关闭；仍登记：`fn:` 转换规则（`TypeRules.co`）未补、值类型（struct）接收者的实例方法组需装箱暂未支持（仍报 `Unresolved field`）、重载方法组取首个同名方法（未按目标函数类型决议重载）、基类继承的实例方法组经派生类接收者未支持。

## 未发布（2026-12-24）

### P2 第十一片：void 返回 lambda（Action 委托目标上下文注入）✅
- **缺口**：`Action` 委托的 lambda 写法（`let a: (i32)->void = (x:i32)=>Log(x)`）报 `Cannot return 'void' from function '__lambda_0' returning 'i32'`。根因：`PrepareLambdas` 在函数符号注册（`WalkTopMembers`）之前运行，`InferAstExprType` 对方法调用保守返回 `i32`，无法从 AST 推得 void 返回；合成的 `__lambda_N` 返回类型被固定为 `i32`，与 void 体不匹配。
- **修复（目标上下文注入）**：`Binder.co` `PrepareLambdas` 新增 `targetFnDesc: string` 参数；`VariableDeclaration` 分支从声明处的 `fn:` 类型子句（`let a: (i32)->void`）提取目标描述符，lambda 分支据此覆盖返回类型（`retTy = FnReturnTypeOf(targetFnDesc)`）与 `fn:` 描述符（`fdesc = targetFnDesc`），使合成的 `__lambda_N` 返回 `void`、`fn` 描述符为 `fn:void:P1...`（→ `Action\`N`）。`retTy != "void"` 的返回校验对 void 函数自动跳过，`return <voidCall>` 合法。
- **预扫描顶层函数返回类型（关闭无类型/调用实参 void lambda）**：`InferAstExprType` 对方法调用保守返回 `i32`（函数符号在 `WalkTopMembers` 之后才注册），无类型声明 `let a = (x:i32)=>Log(x)` 与调用实参 `Invoke((k:i32)=>Log(k), 7)` 的 lambda 因此仍推断为 `i32`。`Binder.co` 新增 `_preFnNames`/`_preFnRets`/`_preFnCount` 与 `PrescanTopFunctions`/`RecordPreFn`/`PreFnReturnOf`（`BindCompilationUnit` 在 `PrepareLambdas` 前扫描顶层 `FunctionDeclaration` 的 name→返回类型，跳过类内方法避免跨类同名歧义），`InferAstExprType` 的 `CallExpression` 分支按名查表返回真实类型（`void` 调用得 `void`）。字段经 `Binder.Create` 工厂初始化（自举不支持字段初始化器）。
- **验证**：独立探针（bootstrap CLI 编译运行 + `ilverify` 零错误）：`voidlambda1`=`log=42`（非捕获）、`voidcap1`=`hi world`（捕获 + void）、`voidmulti1`=`p=42`（两参 void lambda）、`voidblk1`=`blk=42`/`typed=42`（块体 void + 目标上下文非 void lambda）、`untypedvoid1`=`ut=42`（无类型声明的 void lambda）、`voidarg1`=`ca=7`（调用实参处的 void lambda）；既有 12 个探针（lambda1/fntype1/methodgroup1/multi1/action1/methodgroup2/capture1/voidmulti/mixed1/capture2/capture4）全部复跑通过。`tools\build-selfhost.ps1` 刷新 fixpoint：bootstrap=out=**629,760 B**、`sha256_equal=True`；`SelfHostCliProbe`+`ComputedPropertyProbe` 通过（6 passed），`SelfHostCliProbe` 新增 `vlam=42`/`vcap=42`/`uvl=42`/`cal=42`（void 非捕获/捕获/无类型/调用实参 lambda）断言。本轮未触碰运行时/IDE/`Z:\Cocoa.Demos`、未改 C# 参考编译器（CodeAnalysis 未重跑，沿用基线 2140 通过/1 预存失败）。
- **已知限制更新**：void 返回 lambda（声明目标上下文、无类型声明、调用实参三形）全部关闭；仍登记：实例方法组（`c.Square` 绑定为字段访问）、`fn:` 转换规则（`TypeRules.co`）未补。

### P2 第十片：函数类型/方法组/lambda 委托元数据泛化（多 delegate 形状 + 闭包捕获字段类型）✅
- **函数类型语法与绑定（`(A,B)->R`）**：自举 `Parser.co` 新增 `ParseFunctionTypeClause`/`ParseFunctionTypeParam`/`ParseTypeReference`（`(` 参数类型逗号分隔，可嵌套函数类型，`[]`/泛型后缀），`Binder.co` `TypeOfClause` 的 `FunctionType` 分支输出 `fn:<ret>:<p1>:<p2>...` 描述符并登记 `_hasFunctionValue`/`NoteFunctionType`；`CheckNode`/`CheckTypeClause` 递归校验函数类型子句；`ExprTypeOf`/`InferTypeOfExpression` 识别 `fn:` 返回类型、间接调用 receiver/delta、`TypeOfClause` FunctionType、`LocalTypeForSig` 的 `fn:` 分支，使 `(i32)->i32` 等作为参数/局部/字段/返回类型可绑定与类型检查。
- **委托元数据泛化（关闭单形状缺口）**：此前仅支持 `Func`2<i32,i32>` 一种形状；多参/void 形状会把 Func`N 定义 TypeRef 行解析错位（`Int32<Int32,Int32>..ctor`/`Int32<Int32,Int32,Int32>.Invoke` MissingMethod）。`IlDriver.co` 新增 `_funcDefRowKeys/Vals/Count` 与 `FuncDefRowForSig`/`FuncDefKeyOf`/`FnRetOf`/`FnParamCountOf`/`FnTypeToSigDesc`：按「每 fn: 描述符一对 `.ctor`/`Invoke` MemberRef + 一个 TypeSpec（GENERICINST CLASS <Action`N/Func`N>）」，每 `(kind,arity)` 一个 `Action`N`/`Func`N` 定义 TypeRef；`memberRefCount` 增加 `2*funcDescCount`；`IlEmitter.co` 新增 `_funcDescs`/`_funcCtorTokens`/`_funcInvokeTokens`/`_funcTypeDefRows`/`_funcCount` 与 `FuncCtorForDesc`/`FuncInvokeForDesc`/`FuncTypeDefRowForDesc`，闭包/method-group/callvirt 发射按描述符选 token，变量声明与调用实参上下文注入目标类型。
- **定义行错位根因（off-by-one）**：`funcTypeRow` 须为 **1-based** 元数据行号（TypeRef 表行 = 数组下标 + 1），原先按 0-based 计算导致 Func`N 定义行指向 `System.Int32` 行 → 所有函数类型探针 ilverify 报 `Int32<Int32,Int32>..ctor`/`.Invoke` 缺失。修复为 `typeRefCount - funcDefCount + 1`；`funcTypeRow` 现为 `typeRefCount - funcDefCount` 数组下标、注册行用 `typeRow` 1-based。
- **闭包捕获字段类型（解除 i32 硬编码）**：`AddEnvClass` 原先将捕获字段与 ctor 形参类型硬编码 `i32`（字符串/布尔等捕获会错型）。`Binder.co` `CollectLocalNames` 增并行 `types` 数组、新增 `LocalDeclTypeOf`（显式类型子句优先，否则由初始化表达式经 `InferAstExprType` 推断）与 `MakeTypeClauseFromDesc`/`MakeFunctionTypeNode`（标识符/`T[]`/`fn:` 三类回构，泛型 mangled 名回退 i32），`PrepareLambdas`/`AddEnvClass` 按捕获项携带真实类型。验证：字符串捕获 `let tag="hello"` + `(k:i32)=>tag.Length+k` → `strcap=5/15`，布尔捕获 → `boolcap=42`，均 ilverify 零错误。
- **跨前端兼容**：`.co` 源不得使用 C# 词法器关键字作标识符——`init`（C# `InitKeyword`）与 `let pi`（C# 前端强制 let 只读）曾使 C# 前端 `Cocoa.CodeAnalysis` 解析/绑定 `Binder.co` 失败（`Unexpected token <InitKeyword>`/`Variable 'pi' is read-only`），改名后 `ComputedPropertyProbe` 通过。另 `dkey.substring(1)` 单参在 C# 前端被拒 → 改 `substring(1, len-1)`。
- **回归**：`SelfHostCliProbe` 新增函数类型用例（单次编译同时覆盖 Func`2/Func`3/Action`1 + 捕获闭包 + 函数类型参数 lambda 实参）：`lambda=42`/`mg=40`/`log=11`/`mg2=42`/`cap=42`/`fn1=42`/`fn2=42`。独立探针（bootstrap CLI 编译运行 + `ilverify` 零错误）：`lambda1`=42、`fntype1`=42、`methodgroup1`=16、`multi1`=42（两参 delegate）、`action1`=42（Action`1）、`methodgroup2`=42（两参方法组）、`capture1`=42（i32 捕获）、`voidmulti`=42（两参 void 方法组）、`mixed1`=42/42/21/99（Func`2+Func`3+Action`1 同编译单元）。
- **验证**：`tools\build-selfhost.ps1` 刷新 fixpoint：128 个 `.co`/1,627,561 B，bootstrap=out=**627,712 B**、`sha256_equal=True`；`SelfHostCliProbe`+`ComputedPropertyProbe` 通过（6 passed，1m53s）；全量 SelfHosting（`COCOA_FAST=1`）**294 通过/9 跳过/2 预存失败**（`BootstrapperSmokeTests.B0_BuildsAndPrintsTokensAndTree` 与 `BootstrapperInterpreterTests.B0_Run_Matches_CShaEvaluator` 的 native 版，均报 `src\Cocoa.Co\Cli\Main.co` 中 `'Path' is not a variable`，与第八片基线完全一致，非本片引入；45m42s）。本轮未改 C# 参考编译器，CodeAnalysis 未重跑（沿用基线 2140 通过/1 预存失败）。未触碰运行时/IDE/`Z:\Cocoa.Demos`。
- **已知限制更新**：完整函数类型参数 `(A,B)->R`、lambda/闭包回调、多 delegate 形状元数据、闭包捕获字段类型四项关闭；仍登记：类类型（对象）局部被 lambda 捕获时在 lambda 体内推断为 `i32`（`GetN(h)` 报 `cannot pass 'i32' to 'Holder'`，预存、需对象捕获类型贯通）、实例方法组（`c.Square` 绑定为字段访问报 `Unresolved field: Calc.Square`，仅静态方法组已通）、void/bool 返回 lambda 返回类型推断默认 `i32`、`fn:` 转换规则（`TypeRules.co`）未补、`[Test]` 框架 `.co` 化、BCL 缺 `Path.GetRelativePath`/`string.Replace`/`string.Split`、Binder 二元整数提升保守、namespace 类内 `static Main` 入口 `no functions`。

### P2 第九片：静态成员类型表门控 + 括号/字面量后缀链 + 显式数组长度表达式 ✅
- **静态类型表门控（关闭第八片登记缺口）**：`IlDriver.co` 中 `emitter.SetClassStaticMethodTypes(staticKeys, staticTypeVals, sc)` 原先位于 `if cmx > 0`（实例方法数）块内；纯静态成员类（`cmx == 0`）的静态属性/静态方法返回类型表从未登记 → `Counter.Value` 类型推断为空、`Console.WriteLine` 选 `WriteLine(string)` 而栈上为 i32 → `InvalidProgramException`，`Counter.Bump()` 返回类型同样丢失。修复：移到 `if sc > 0` 块内与 `SetClassStaticMethods` 一起按静态方法数独立登记。
- **括号/字面量后缀链（关闭第七/八片登记缺口）**：自举 `Parser.co` `ParsePrimary` 对整数字面量、`true/false/null`、集合表达式及 `ParseParenthesizedOrLambda()` 直接返回，未进入 `ParsePostfixChain`，导致 `"abc".Length`、`(expr).ToString()` 在括号后报 `expected CloseParenthesisToken, found DotToken "."`。四处改为 `ParsePostfixChain(...)`，与 C# `Parser.cs` `ParsePostfixExpressions` 行为对齐；`(expr).member/call/index[...]`、字面量成员调用与集合表达式后缀链统一。
- **显式数组长度表达式（关闭 P1 第三片/第五片登记缺口）**：自举 `Binder.co` `ArrayCreationExpression` 用 `BuildBound(node.Child(lj)) as BoundExpression` 取长度，`MemberCallExpression` 等返回 legacy plain `Node` 时 `as` 得 null → 长度发射退化为字面量 `0`（`new i32[src.Get()]` 分配空数组、`arr.Length == 0`）。修复：为 null 时改用 `BoundNodeFactory.Build(builtLen)` 包装成 typed bound 节点。
- **回归**：`SelfHostCliProbe` 属性回归段新增 `(p.Age).ToString()`=`Paren=10`、`(p.Age + 5).ToString()`=`ParenSum=15`、`(src.Get()).ToString()`=`ParenCall=3`、`new i32[src.Get()]` 后 `arr.Length`=`ArrLen=3`、`"abc".Length.ToString()`=`LitLen=3`；独立 `staticprop` 用例（仅静态成员、实例方法数 0）保留 `DirectBefore\n5\nDirectAfter` 并新增 `(Counter.Value).ToString()`=`ParenStatic=5`。
- **验证**：`tools\build-selfhost.ps1` 刷新 fixpoint：128 个 `.co`/1,597,579 B，bootstrap=out=**616,960 B**（SHA256 `72A66E31C5F03714068542F2D8597F9BBF4A882CF953ABC982915F84DA93929F`）、`sha256_equal=True`；`SelfHostCliProbe` 通过（1 passed，1m11s）；`SelfHostSelfTestProbe`/`RebuildB1Probe`/`FixpointProbe` 通过（3 passed，23s），`RebuildB1Probe` 产 B1=B2=**548,352 B**（SHA256 `CC12CDE5186D920F…`）；本轮未改 C# 参考编译器，CodeAnalysis 未重跑（沿用基线 2140 通过/1 预存失败）；全量 SelfHosting 未重跑（沿用第八片 294 通过/9 跳过/2 预存失败），本轮以 fixpoint + 上述探针为门禁。未触碰运行时/IDE/`Z:\Cocoa.Demos`。
- **已知限制更新**：静态成员类型表 `cmx==0` 门控、括号成员访问、字符串字面量 `.Length`、`new i32[c.Get()]` 裸调用长度退化四项关闭；仍登记：完整函数类型参数（`(A,B)->R`、lambda/闭包回调）、`[Test]` 框架 `.co` 化、BCL 缺 `Path.GetRelativePath`/`string.Replace`/`string.Split`、Binder 二元整数提升保守、namespace 类内 `static Main` 入口 `no functions`。

### P2 第八片：静态字段/属性初始化器合成 `.cctor` ✅
- **缺口**：第七片登记的静态字段初始化器仍并入每个实例的 `.ctor`，每次构造都会重置静态字段（真实样例 `CSharpClass` 的 `Person.Count` 两次打印 `1`/`1`，正确应 `1`/`2`）。
- **绑定**：`Binder` 字段初始化表新增 `_fieldInitIsStatic` 与 `AddFieldInit(..., isStatic)`（static 自动属性后备字段同样标记）；`BindClassDeclaration` 末尾调用 `SynthesizeStaticConstructor`，为含 static 初始化器的类在方法表末尾合成 `static .cctor`（按声明序只收集 static 项），实例初始化语句继续并入源 `.ctor`；`MakeFieldInitStatement` 对 static 项生成裸 `NameExpression` 赋值（不再生成 `this.field`）。
- **发射**：`IlDriver` 沿用类行布局公式为 `.cctor` 分配独立 MethodDef 行（位于普通方法之后）；新增 `IsSpecialMethodName`/`ClassHiddenMethodCount`，在方法查找表、继承/接口别名、当前类方法表构建中同时排除 `.ctor`/`.cctor`；`.cctor` 使用 `private static hidebysig specialname rtspecialname`（flags `0x1891`）、无 hidden `this` 的 `void()` 签名，普通 `EmitBody` 经 `_curFieldIsStatic` 表发射 `stsfld`/`ldsfld`。
- **回归与端到端**：`SelfHostCliProbe` 将 `Person.Count` 初值改为 `10`（避免默认值 0 掩盖 `.cctor` 未执行），断言 `Count1=11`/`Count2=12`；真实样例 `samples\Classes\CSharpClass` 经自举 CLI `build`（临时副本 TFM 改 net9.0）产出 `CSharpClass.exe`，独立运行输出 `Bob`/`18`/`19`/`Hello, Alice`/`1`/`2`、exit=0；临时探针验证 static 字段 `Counter.Value: i32 = 5` 无实例构造直接读取得 `5`，以及 `Count = 5 + 5` 初始化表达式两次构造后为 `11`/`12`。
- **验证**：`tools\build-selfhost.ps1` 刷新后 128 个 `.co`/1,596,528 B，bootstrap=out=**616,960 B**、`sha256_equal=True`；`SelfHostCliProbe`、`SelfHostSelfTestProbe`、`RebuildB1Probe`（B1 = 540,160 B）、`FixpointProbe` 通过；全量 SelfHosting（`COCOA_FAST=1`）**294 通过/9 跳过/2 预存失败**（B0 native 的 `BootstrapperInterpreterTests.B0_Run_Matches_CShaEvaluator` 与 `BootstrapperSmokeTests.B0_BuildsAndPrintsTokensAndTree`，均报 `'Path' is not a variable`，非本片引入）；本轮未改 C# 参考编译器，CodeAnalysis 未重跑（沿用上轮基线 2140 通过/1 预存失败）。本轮未触碰运行时/IDE/`Z:\Cocoa.Demos`。
- **已知限制更新**：`.cctor` 语义限制解除，第七片对应待办关闭；括号成员访问 `(expr).ToString()` 仍存（预存）；另发现静态属性跨类访问（如 `Counter.Value`）触发 `InvalidProgramException`（无初始化器时同样复现，属预存静态属性发射缺口），本片未扩展修复、留待后续片。

### P2 第七片：方法体内裸读实例属性缺口 + `Console.WriteLine` 重载 + 跨类静态字段访问 ✅
- **缺口（本轮主目标）**：自举编译器方法体内"裸读/裸写实例属性"（C# 隐式 `this.Prop`）无法绑定与发射——`Binder.IsKnownName` 只认实例字段不认实例属性、`EmitExpression` 的 `VariableExpression`/`AssignmentExpression` 分支只发字段。修复：`Binder` 新增 `ClassPropertyOwner`（沿基类链镜像 `ClassFieldOwner`）与 `ClassPropertyTypeOf` 重构，`IsKnownName`/`InferTypeOfExpression` 认属性；`IlEmitter` 新增 `CurClassPropertyType`、`ExprTypeOf` 两分支认属性、`VariableExpression` 发 `ldarg.0 + callvirt/call get_X`、`AssignmentExpression` 发 `set_X`（void 不留值）、`ProducesValue` 对裸属性写返回 false（与字段一致，避免 void setter 后 `Pop` 下溢）。验证：`P.Bump`（`Age = Age + 2; return Age`）IL 正确（`ldarg.0; callvirt get_Age; ldc.i4.1; add; ret`，无 `pop`）。
- **根因①（预先存在、阻塞一切类样例）**：`Console.WriteLine`/`Write` 实参为非字面量（变量/成员访问/方法调用）时，static `IlDriver.FirstArgType` 无 binder 表、保守回退 `string` → MemberRef sig 写成 `void WriteLine(string)`，但压栈的是 i32 → CLR 校验 `InvalidProgramException`（此前误判为属性元数据损坏）。修复：收集期（IlDriver）把 `WriteLine`/`Write` 的 `i32`/`string` 两种重载都注册（`EnsureBcl`），发射期（IlEmitter 新增 `FirstArgTypeForBcl`）按 binder `ExprTypeOf` 解析实参真实类型选对应 sig；空类型回退 `FirstArgType`。`arg`/`var`/`field`/`inside` 复现全部跑通（打印 4/4/7/2）。
- **根因②（同阻塞链）**：跨类属性访问 `p.Age` 的 `ExprTypeOf(MemberAccessExpression)` 未查属性 getter 返回类型 → 类型推断为空 → WriteLine 重载退化为 string。修复：`ExprTypeOf` 成员访问分支补 `ClassMethodType(owner + ".get_" + name)`。`p.Age` 复现打印 10。
- **根因③（同阻塞链）**：跨类静态字段访问 `Person.Count` 发射为 `ldfld`/`stfld`（无接收者 → 栈失衡），应为 `ldsfld`/`stsfld`。修复：`IlDriver` 构建 `fieldStaticsX`（沿基类链镜像 `fieldKeysX`），`SetClassFields` 增加 `isStatic` 表；`IlEmitter` 新增 `ClassFieldIsStatic`，成员访问读写路径对 static 字段发 `Ldsfld`/`Stsfld`（不发射接收者）。`CSharpClass` 端到端由 `InvalidProgramException` 变为可运行。
- **端到端**：真实样例 `samples\Classes\CSharpClass\main.co` 经自举 CLI `compile` 产出 DLL，独立运行输出 `Bob`/`18`/`19`/`Hello, Alice`/`1`/`1`（属性、构造、字符串拼接、方法调用、静态字段访问全通）。
- **已知限制（登记不掩盖）**：static 字段初始化器仍在 `.ctor` 内以 `stsfld` 发射（未合成 `.cctor`），每次构造把 `Count` 重置为 0，故 `Person.Count` 两处打印均为 `1`（正确应 `1`/`2`，待 `.cctor` 支持后收紧）；括号成员访问 `(expr).ToString()` 仍不支持（此前已登记）。
- **验证**：`SelfHostCliProbe` 扩展裸属性读写/跨类属性访问/WriteLine 非字面量/跨类静态字段回归用例，通过；`SelfHostSelfTestProbe`、`RebuildB1Probe`（B1 = **540,160 B**）、`FixpointProbe` 通过；`tools\build-selfhost.ps1` 128 个 `.co`/1,587,997 B，bootstrap=out=**615,936 B**、`sha256_equal=True`。本轮未触碰运行时/IDE/`Z:\Cocoa.Demos`。

## 未发布（2026-12-17）

### P1 第五片：修复自举 `.coa` checksum（`string(x)` 装箱 + `Sha256` 位长）✅
- **根因①（emitter）**：`IlEmitter` 的 `string(x)` 原先只识别变量/字面量，其余实参一律按 `i32` 装箱，导致 `string(char(65))` 输出 `"65"`、`string(char(48+7))` 输出 `"55"`、`string(s[0])` 输出 `"120"`；`Sha256.Hex8` 的 `string(char(nib))` 因此产出十进制码串而非 hex，checksum 变成 139 位数字串。修复：`StringArgTypeOf` 改走 `ExprTypeOf(arg)` 并映射到可装箱类型（`char`/`bool`/`string`/`f64`/`i32`，`f32` 升 `f64`，用户 enum/struct 仅在有装箱 token 时），`string(x)` 发射先 `EmitExpressionAs` 保证栈上值与装箱类型一致；`ExprTypeOf` 补字符串下标 → `char`、`ToString`/`substring` 返回 `string`、`ToCharArray` → `char[]`。语义对齐 C#：`string(char)` 为字符本身（不再输出十进制码）；`CoaText.Unescape` 原 substring 实现保持不变，仅更新注释。
- **根因②（Sha256）**：`let bitLen = i64(n) * 8` 被自举 Binder 二元表达式推断为 `i32`，随后的 `>> 32..56` 被 IL 按 i32 掩码成 `>> 0..24`，写入错误位长（空串恰好不受影响）；`Sha256.co` 显式标注 `let bitLen: i64 = i64(n) * 8`。Binder 二元整数提升仍为已知限制，本轮不扩大改动面。
- **回归**：`SelfHostCliProbe` 增加 `string(char(65))`/`string('B')`/`string(s[0])`/`string(1 == 1)` 实跑断言（`A=A`/`B=B`/`C=x`/`D=True`），以及自举产 `.coa` checksum 与 .NET SHA256 的精确比对（`cocoa build` 产物及 `inspect` 显示值），均通过。
- **验证**：`SelfHostCliProbe`、`SelfHostSelfTestProbe`、`RebuildB1Probe`（B1 = **540,160 B**）、`FixpointProbe`（B2==B1）通过；`tools\build-selfhost.ps1` 退出 0 —— 128 个 `.co` / **1,547,130 B**，bootstrap=out=**598,016 B**（SHA256 `BC9D8C2FCC673694…`），`sha256_equal=True`；刷新 bootstrap 后复跑定向门禁通过；全量 `Cocoa.Tests.SelfHosting` 批 **305 项 = 294 通过 / 9 跳过 / 2 预存失败**（B0/B1 `BootstrapperInterpreterTests`，C# 前端 `Cocoa.Co.cosln` 无法绑定 SDK `Path`，与基线一致；58m12s）。本轮未触碰运行时/IDE/`Z:\Cocoa.Demos`。
- **已知问题更新**：第四片登记的 `.coa` checksum 非 hex 问题已解决；字符串字面量 `.Length` 触发 `EmitExpression null`、`new i32[c.Get()]` 裸调用长度退化、BCL 缺 `Path.GetRelativePath`/`string.Replace`/`string.Split` 仍为已知缺口；自举 Binder 对 `let` 二元整数表达式保守推断 `i32` 的限制仍在（本片以显式类型标注规避）。

### P1 第四片补充：bootstrap 刷新至 597,504 B（解除占锁阻塞）🔓
- **解除占锁**：僵尸 dotnet 进程（PID 21628）仍拒绝 `taskkill`，但其句柄允许重命名（`Move-Item` 成功）：先把被锁的 `tools\cocoa-co\bootstrap\Cocoa.Cli.dll`（556,032 B）移入 `.git` 内备份（不进入工作树/版本库），再把第四片 fixpoint 产物写入原路径（**597,504 B**，SHA256 `5957F5FF975D315D…`）。
- **验证**：`tools\build-selfhost.ps1` 退出 0 —— 128 个 `.co` / 1,545,617 B，`bootstrap=out=597,504 B`、`sha256_equal=True`；`SelfHostCliProbe`、`SelfHostSelfTestProbe` 复跑 2/2 通过；`RebuildB1Probe` 产 B1 = **540,160 B**、`FixpointProbe` `B2==B1`（540,160 B，`FIXPOINT OK`）。
- **基线刷新**：committed bootstrap 556,032 → **597,504 B**；B1 基线 510,464 → **540,160 B**（P1 第三片新增 `CoaFormat` 6 文件与 Binder/IlDriver 修复后的实测值，此前多份文档仍沿用第二片数字）。

### P1 第四片：自举 CLI `add/remove reference` + `inspect` 命令面 🧰
- **`add`/`remove reference`**：`Cli/Main.co` 新增 `CliRunAdd`/`CliRunRemove`/`CliRunReference`（共用解析与执行体），支持 `-p/--path <项目>`（含 `--path=<值>` 内联）与 `reference` 子动词、`--help`；缺省用当前目录唯一 `.coproj`（`CliResolveCoprojPath`，不取 `.cosln`）；`-p` 目标校验存在性与 `.coproj` 扩展名；引用值以 `CliReferenceValue` 规范化（相对项目目录、`\`→`/`，对齐 C# `ToRelative`+`Normalize`），去重时输出 `Reference '<x>' is already present`（退出 0）。
- **相对路径自实现**：自举 BCL 无 `Path.GetRelativePath`/`string.Replace`/`string.Split`，故新增 `CliRelativePath`（按 `/` 求公共前缀、生成 `../` 段、不同盘符回退绝对路径）与 `CliPathSegments`/`CliSegCount`/`CliSegAt`（以 `\n` 承载段序列），`../lib/lib.coproj` 与绝对路径可归一到同一存储值。
- **行式 `.coproj` 编辑**：`CliHasReference`/`CliInsertReference`/`CliAppendItemGroup`/`CliRemoveReferenceLines`/`CliIsReferenceLine` 复用 `CliLineAttr` 做纯文本行级增删，保留原排版（C# 侧走 `System.Xml.Linq` DOM 并整体重排）；首个非自闭合 `<ItemGroup>` 内追加 `<Reference Include="..." />`，全无可用组时新增 `<ItemGroup>`（置于 `</Project>` 之前）；`remove` 无匹配时报 `reference '<x>' was not found`（退出 1）。
- **`inspect <file.coa>`**：`CliRunInspect`/`CliIsCoaAssembly`/`CliChecksumValue` 打印 `.coa` 顶层节汇总（`(coa COCOA 1` 头校验、`symbols`/`bodies`/`manifest`/`branding` 存在性、`(source` 负载字节数经 `CoaReader.ExtractSource`、`sha256:` 存值）并附 `CoaReader.CanonicalDump` 的符号签名视图；错误分支覆盖缺参数、文件不存在、非 `.coa`。
- **行为差异清单（相对 C# CLI，登记不掩盖）**：① `inspect` 面向 `.coa` 文本程序集，而 C# 版读 native PE/ELF 元数据（自举侧尚不能产 native，`-b native` 明确未支持，属 P3）；② 错误统一写 stdout（与自举 CLI 既有命令一致；C# `ReferenceCommand` 写 stderr）；③ 引用增删为行式编辑而非 XML DOM（保留原排版；所有 `<ItemGroup>` 均自闭合时新增组位置在 `</Project>` 之前，C# 版插到最后 `<PropertyGroup>` 之后）；④ verb 与 `.coproj` 扩展名用大小写敏感比较（C# 用 `OrdinalIgnoreCase`）；⑤ 相对路径前缀比较为 ordinal（C# `Path.GetRelativePath` 大小写不敏感）；⑥ 自举产 `.coa` 的 checksum 当时由 `Cocoa.CoaFormat.Sha256.Hash` 生成非 64 位 hex 的数字串（已由第五片修复，现为正确 64 位小写 hex），`inspect` 原样显示存值。
- **已知问题（登记不掩盖）**：① 字符串字面量上直接取 `.Length`（如 `"(checksum sha256:".Length`）触发 codegen 的 `EmitExpression null`（全库首次触达该模式），本切片先缓存到局部（`let magic = "..."` + `magic.Length`）绕行，未改 codegen；② 自举产 `.coa` 的 checksum 经与 `.NET SHA256` 比对确认**不是正确的小写 hex**（C# 侧与 `build-sdk` 产出的 `.coa` 均为 64 位 hex，`cocoa build` 产出的却是 139 位纯数字），定位到 `Cocoa.CoaFormat.Sha256`（第二片的数组长度 codegen 缺口同类症状），本切片不改 codegen，仅由 `inspect` 如实暴露（已于上方第五片修复：`string(char)` 装箱与 `bitLen` 显式 i64）。
- **回归测试**：`SelfHostCliProbe` 扩展覆盖 `add/remove reference --help`、默认目录解析 + `../lib/lib.coproj` 相对值与排版保留、绝对路径去重、裸名增删、`remove` 未找到、unknown verb、缺文件、非 `.coproj`、无项目；`inspect` 覆盖节汇总 + 符号签名 + 缺参/缺文件/非 `.coa` 错误分支。
- **验证**：`SelfHostCliProbe` 全绿（CLI = **597,504 B**，自举 fixpoint `cli == cli2`）；冻结 bootstrap（556,032 B）直接编译当前源码产出同尺寸 fixpoint CLI，`wt-cli.dll`/`wt-cli2.dll` 597,504 B 一致。
- **待办（环境阻塞，2026-12-23 已解除：见上方「P1 第四片补充」，bootstrap 已刷新为 597,504 B）**：`tools\cocoa-co\bootstrap\Cocoa.Cli.dll` 仍被本机无法终止的僵尸 dotnet 进程占锁（第三片登记的同一进程），本轮无法写入新 fixpoint **597,504 B**，**故本次提交未改动该文件**（仍为 556,032 B，且它仍能直接编译当前源码，故本切片验证不受影响）；锁释放后重跑 `tools\build-selfhost.ps1` 即可刷新 fixpoint 并重跑其断言。

### P1 第三片：`.coa` 语义加载 + `OutputType=Cocoa` `.coa` 发射 + `build-sdk` 切自举 CLI 🚀
- **`.coa` 模块迁入**：`Cocoa.CoaFormat` 整体并入 `src\Cocoa.Co\Cocoa.Compiler\Format`（`CoaText`/`CoaReader`/`CoaWriter`/`CoaWriterBodies`/`CoaBranding`/`Sha256`），删除独立的 `Cocoa.CoaFormat.coproj`，自举管线库统一由 `Cocoa.Compiler.coproj` 承载；`.coa` 布局（`(coa COCOA 1` → `(symbols)` → `(bodies)` → `(manifest (requires any))` → `(branding ...)` → `(source <escaped>)` → `)` → `(checksum sha256:...)`）不变。
- **`.coa` 语义加载打通（A4）**：`CoaReader.ExtractSource` 线性扫描 + 深度跟踪定位顶层 `(source`，逐字符取负载改为 `substring(j, 1)`（原 `string(text[j])` 走的是 `string(char)` 十进制码语义；该 bug 已由第五片修复），并剥掉负载末尾未转义的表单终结符 `)`；`CoaText.Unescape` 重写为 substring 取单字符（当时本编译器 `string(char)` 语义是十进制码串、`string(string)` 才是恒等，原先 `sb + string(c)` 把负载还原成了纯数字串），`'x'` 字面量改 `"x"` 比较，`\u`/`\0` 分支保持原样；`CliHandleReference` 对裸名 `<Reference Include="X" />`（无 `.coa`/`.dll` 但 `sdkSourceDir\X\` 存在）交由既有 `CliCollectSdkSources` 自动加载并返回 true（避免重复注入同名定义）；跨库 `.coa` 负载 → 符号/体注入与体链接打通。
- **`OutputType=Cocoa` `.coa` 发射（A3）**：`tools\build-sdk.cmd` 改为纯 ASCII 注释（cmd 误解析 UTF-8 中文）并委托新增 `tools\build-sdk.ps1`，全程自举 CLI（冻结 bootstrap 编译 master.co 得新 cli.dll，再以该 cli 构建 SDK；C# `Cocoa.Cli` 既不构建也不调用）；产物收集到 `tools\cocoa-sdk`（gitignore），`src\Cocoa.Cs\libs\*.coa`（C# 跟踪夹具）不动。
- **自举修复**：`Binder.co` 补 `EnsureCtorChainCapacity`（`BindCtorChain` 扩容）、`IsClassFacade`→`IsFacadeClass` 统一、边界安全的枚举访问器；`IlDriver.co` 两处 `new i32[binder.GetEnumCount()]` 改为先把计数缓存到局部再分配（配 `RegisterFacadeEnumRows` 辅助提取），`System.Core\IO\Enums.co` 不再崩溃；`FunctionSymbol.co`/`Parser.co`/`IlEmitter.co`/`CoaWriter.co`/`Sha256.co` 配套。
- **已知问题（登记不掩盖）**：① 数组长度用裸方法调用 `new i32[c.Get()]` 发射 `ldc.i4.s 0`（HEAD 冻结 bootstrap 下 `run-exit=2`、期望 3 亦如此，确认为预存；裸调用被丢弃、内嵌算术或经局部则正常），本切片以局部缓存计数绕行，未改核心 codegen；② `file` 是 C# 词法器关键字（`CliRelativeUnder(root: string, file: string)` 已改名 `filePath`，C# 前端现可解析 `Main.co`），但 C# 前端构建 `Cocoa.Co.cosln` 仍在 SDK `Path` 绑定处失败，故 B0/B1（`BootstrapperInterpreterTests` 及其兄弟用例）为预存失败（HEAD 即因 `file` 解析而失败）。
- **验证**：`tools\build-sdk.cmd` 退出 0、SDK 0 error / 0 warning，`System.Core.coa` = **284,736 B**、`System.Collections.Immutable.coa` = **3,211 B**；`SelfHostCliProbe` 全绿（CLI = **588,288 B**，自举 fixpoint `cli == cli2`；facade 枚举 SdkCase、跨库消费者三例 + 顶层函数 `r=42`、BCL IO）；Coa 套件（reader/writer/bodies/oracle/resolve + `FixpointProbe`/`RebuildB1Probe`/`BuildWithLibraryProbe`/`SdkInjectionProbe`/`BrandingParityProbe`/`SelfHostSelfTestProbe`）294 passed / 9 skipped / 2 预存失败（B0/B1 如上）；`SelfHostSelfTestProbe` 以冻结 bootstrap 编译当前源码仍产出有效 dll。
- **待办（环境阻塞，2026-12-23 已解除：见上方「P1 第四片补充」）**：`tools\cocoa-co\bootstrap\Cocoa.Cli.dll` 被本机一个无法终止的 dotnet 进程占锁（非提权，`taskkill`/`wmic terminate`/`wmic process call terminate` 均拒绝，`tasklist /m` 显示无进程加载该 dll，判定为孤儿僵尸句柄，重启后释放），本轮无法写入 **588,288 B** 新 fixpoint，**故本次提交未改动该文件**（仍为 P1 第二片的 556,032 B，且它仍能直接编译当前源码，故 A3/A4 均不受影响）；锁释放后重跑 `tools\build-selfhost.ps1` 即可刷新 fixpoint 并重跑其断言。

### P1 第二片：自举 CLI `build`（`.coproj`/`.cosln`）+ SDK 按需加载 + BCL 补齐 🛠️
- **自举 BCL 补齐**：`Binder.co` 补 `Directory.GetDirectories`、`Environment.GetEnvironmentVariable` 返回类型推断；`IlDriver.co` 新增 `Directory.GetDirectories`、`File.Copy`、`File.ReadAllBytes`、`Environment.GetEnvironmentVariable` RequestBcl/EnsureBcl（含 `szarray:u8` 签名与 `IlEmitter.co` 返回栈差 `bret`）；修复 `.ToString()` 实体调用未登记 `usesConvert` 导致 `Convert.ToString(object)` MemberRef token 为 0（运行时报 `BadImageFormatException: Bad method token`）的问题，生成的控制台模板项目现可经自举 CLI 构建并运行。
- **自举 CLI `build` 命令**：`Cli/Main.co` 新增 `build <project-or-solution>` / `build -p <path>`，支持 `-o`、`-f`（executable/library/cocoa，cocoa/`OutputType=Cocoa` 报明确未支持错误）、`-r`、`-b`（dotnet/managed-fx/managed-net，native 明确拒绝）、`--dotnet-runtime`、`--debug`/`--release`、`--sdk`、`--platform`、`--no-incremental`、`--help`；`.coproj` 解析 AssemblyName/OutputType/TargetFramework/Configuration/OutputPath/Source/Reference/Content（简化行扫描，未求值条件组与 `.user`）；`.cosln` 顺序构建 `Project Include` 项目；源码 glob 支持 `*.co`、子目录与 `**` 递归并去重排序；输出默认 `bin/<Config>/managed/<tfm>/<AssemblyName>.{exe,dll}`（显式 `OutputPath` 优先），net5+ 可执行产物写 `<stem>.runtimeconfig.json`；`Content CopyToOutput=true` 按相对路径复制（越界回退文件名）；库工程无顶层 `Main` 时合成空 `Main` 重试以产出 DLL。
- **引用与 SDK 加载**：引用校验 `.coproj`（内联其源码注入）、`.dll`（校验并复制到输出目录）、`.coa`（校验存在；裸 `System.*` 名按 `COCOA_SDK`/`COCOA_STDLIB`/向上搜索 `src\Cocoa.Cs\libs`、`tools\cocoa-sdk`、`lib` 的 `System.Core.coa` 解析；非 System `.coa` 语义加载暂未接线并给 warning）；SDK 源码按需加载（`--sdk` / `COCOA_SDK_SRC` / `COCOA_SDK` 源目录标记 / 向上搜索 `src\Cocoa.SDK`）仅注入源码实际用到的 `List/Dictionary/HashSet/Queue/Stack/NonGeneric/Enumerable/ImmutableArray` 定义，避免全量 SDK 注入的超时/越界问题；完整 `.coa` 语义读取与 `.coa` 发射留待后续 P1 片。
- **回归测试**：`SelfHostCliProbe` 扩展覆盖 `build --help`、控制台模板构建运行（net9.0 + runtimeconfig、输出路径）、库模板构建、解决方案构建运行、`**/*.co` 递归 + `--release` 默认布局 + `Content CopyToOutput`（含目录外文件）、`-o` 覆盖、`--sdk` 按需 SDK 注入 + `List<i32>` 求和运行 + 裸 `System.Core` 引用向上解析、缺失引用/.coa 输出/缺参数/非法扩展名/native 后端/`--debug --release` 冲突错误，以及 BCL 探针新增 `Directory.GetDirectories`/`File.Copy`/`File.ReadAllBytes`/`Environment.GetEnvironmentVariable`。
- **验证**：`RebuildB1Probe` B1 = **510,464 B**（ilverify 0）、`FixpointProbe` B2==B1；`SelfHostCliProbe` CLI/bootstrap = **556,032 B**（ilverify 0，cli==cli2）；`SelfHostSelfTestProbe`（FAIL: 0）、`SdkInjectionProbe`（2/2）通过；`tools\build-selfhost.ps1`：122 个 `.co`（1,447,546 B），bootstrap=out=556,032 B、`sha256_equal=True`、退出 0。本轮仅改自举编译器/CLI/测试/bootstrap 与文档，未触碰运行时/IDE/`Z:\Cocoa.Demos`。

### IDE 新建项目新增界面（UI Cocoa）模板 🪟
- **模板文件与注册**：`src\Cocoa.IDE\Templates\ui` 新增 `template.xml`（Key `ui`、Category `UI`、Label `UI Cocoa`）、`Project.coproj`（`OutputType=Executable`、`Subsystem=Windows`、`Platform=anycpu`、`TargetOS=Windows`，引用 `System.UI`/`System.UI.Skia`，Content 复制 `libCocoaUISkia.dll`/`libSkiaSharp.dll`）、`Program.co`（`RetainedSkiaHost.Run(new MainWindow())`）、`MainWindow.co` 与 `MainWindow.Design.co`（设计器可打开的初始窗体，含 COCOA 源码头）；`NewProjectService` 增加 `ui` 内嵌兜底并在创建 UI 项目时从 IDE/SDK 位置复制两个原生运行时 DLL。
- **向导与输出**：`NewProjectDialog` 类别顺序加入 `UI`（位于 Console 与 Library 之间），`Icons.ForTemplate("ui")` 使用窗体图标；修复默认 `Managed` 后端被写成无效 `<Backend>Managed</Backend>` 的问题（托管保持按 TFM 推断，仅显式 Native 写入）。IDE 工程随带 `System.UI.coa`/`System.UI.Skia.coa` 与 `libCocoaUISkia.dll`（条件存在时复制），`tools\build-ide.cmd` 同步复制 UI `.coa` 到 `SDK`。
- **验证**：新增 `RetainedR934IdeUiTemplateTests`（2/2 通过：模板选项包含 `ui`/`UI`；`CreateWithSolution("ui", ...)` 生成 `.cosln`、三类 `.co`、`.coproj` 与运行时 DLL，校验头部/引用/字段/项目解析且无无效 Backend）；用 C# CLI `build` 编译生成模板项目成功并产出 `MyUiApp.exe` + `.Managed.dll` + 运行时 DLL；IDE Debug 与 `Z:\Cocoa.Demos\ide` Release 自包含发布冒烟启动存活；发布目录包含 `Templates\ui`、`System.UI.coa`、`System.UI.Skia.coa`、`libCocoaUISkia.dll`、`libSkiaSharp.dll`。

### P1 首片：自举 BCL 文件系统/路径 + 自举 CLI new/list/clean/--help 🧰
- **自举编译器 BCL facade**：`Binder.co` 补 `File.Exists`、`Directory.Exists/GetCurrentDirectory/GetFiles`、`Path.Combine/GetFullPath/GetFileName/GetDirectoryName/GetFileNameWithoutExtension/GetExtension` 返回类型推断；`IlDriver.co` 为 `File.Exists/Delete`（复用既有 File 父行 11）与 `Directory.*`/`Path.*`（动态 RequestBcl + `DirectoryInfo` 类型登记）补齐 MemberRef；`IlEmitter.co` 增加对应返回类型与静态返回调用的栈差 `bret - argCount`，并对返回 `DirectoryInfo` 的 `Directory.CreateDirectory` 显式 `Pop`。
- **元数据行顺序修复**：`convertMemberRow` 改到 RequestBcl 合并之后再计算，消除新增 BCL 请求与 `Convert.ToString(object)` MemberRef 行/类 ctor/Func 行重叠导致的空 MemberRef 名/签名（自举编译 `InvalidProgramException` 根因）。
- **自举 CLI 命令面**：`Cli/Main.co` 新增 `--help/-h/-?`（含子命令帮助入口）、`new`（console/library/cocoa/solution，默认 TFM net48、`--dotnet-runtime`、`-n/-o/-t`，模板/头部与 C# CLI 对齐并含 `CocoaBranding.SourceHeader()`）、`list templates|projects|references`（`-p` 支持项目/解决方案/目录）、`clean`（按 `.coproj`/`.cosln` 删除 `obj`/解析 `<OutputPath>`/`bin`）；仍全部内聚在 `Cli/Main.co`，不改变自举构建脚本拼接规则。
- **回归测试**：`SelfHostCliProbe` 扩展覆盖 `--help`、`list templates/projects/references`、四种 `new` 模板与选项/错误分支、`clean` 项目/解决方案/默认目录，以及编译并运行 File/Directory/Path BCL 探针（含 `File.Delete`、`Directory.Delete`、路径拼接与扩展名）；`tools\build-selfhost.ps1` 仍为 122 个 `.co`（1,408,233 B）拼接。
- **验证**：`RebuildB1Probe` B1 = **509,440 B**（ilverify 0）、`FixpointProbe` B2==B1；`SelfHostCliProbe` CLI/bootstrap = **532,992 B**（ilverify 0，cli==cli2）；`SelfHostSelfTestProbe`（FAIL: 0）、`SdkInjectionProbe`（2/2）通过；`tools\build-selfhost.cmd`：bootstrap=out=532,992 B、`sha256_equal=True`、退出 0。本轮仅改自举编译器/CLI/测试与 bootstrap，未触碰运行时/IDE/`Z:\Cocoa.Demos`。

### COCOA 品牌标识：产物/模板/CLI/IDE 嵌入 ✅
- **单一事实源**：C# `Cocoa.CodeAnalysis.CocoaBranding` 与 Co `Cocoa.Compiler.CodeGen/CocoaBranding.co`、`Cocoa.CoaFormat/CoaBranding.co` 保存同一份 6 行 ASCII Logo（414 字节，固定字节无时间戳）与版本 `1.0.0`；`BrandingParityProbe` 锁定 C#/Co Logo、注释头、版本字节一致。
- **静默嵌入**：托管 PE 元数据根追加 `#CocoaLogo` 流（流数 6）；native PE/ELF `.cocoa` 元数据根追加 `#CocoaLogo` 流；`.coa` 根写入 `(branding "...")` 节点（C#/Co 双写、C# 读侧兼容忽略，checksum 覆盖）；不打印程序 banner，不改用户手写源码。`EmitArtifactCache` 升级 `v2` 防止复用旧 Logo 前产物。
- **生成源码与界面**：CLI `--version`/`-V` 与 IDE About 对话框显示 Logo；CLI `new` 模板、IDE 模板、C#/Co 设计器生成表单/用户控件、`.Design.co` 头部写入 Logo 注释头。
- **验证**：`CocoaBrandingArtifactTests`（Logo 格式、托管 PE、native PE、ELF、`.coa` 5 项）、`BrandingParityProbe`、`CoaWriterTests`、`ManagedPeWriterDifferentialTests`、`CocoaCompilerCliTests`（`--version`、`new` 头）、设计器回归通过；`RebuildB1Probe` B1 = 505,856 B（ilverify 0），`SelfHostCliProbe` CLI = 508,416 B（ilverify 0），`tools\build-selfhost.ps1` bootstrap=out=508,416 B、`sha256_equal=True`，`FixpointProbe`/`SelfHostSelfTestProbe`/`SdkInjectionProbe` 通过；重建 `System.Core.coa`/`System.Collections.Immutable.coa`/`System.UI.coa`/`System.UI.Skia.coa` 并同步 `Z:\Cocoa.Demos\lib`，同步 `Z:\Cocoa.Demos\ide` 与 `compiler` 后 `build.bat` 构建通过且 `Demo.exe` 含 `#CocoaLogo`。

### P0：修复自举门禁并刷新 bootstrap ✅
- 根因：① committed bootstrap（2026-11-25，429,568 B）早于 B3o `.Length` 局部推断等修复，编译当前源码时把 `IlMetadataBuilder.EmitTables` 的局部退化为 `object`，导致 ilverify/JIT `InvalidProgramException`；② `.co` Binder 缺 `File.ReadAllText`/`File.ReadAllBytes` 返回类型推断，自举 CLI `Main.co` 的 `src`/`source` 局部退化为 `object`（3 条 ilverify 错误）。
- 修复：`Binder.co` `InferTypeOfExpression` 补 `ReadAllText -> string`、`ReadAllBytes -> u8[]`；`SdkInjectionProbe` 新增 `file-readalltext-infer` 回归；用 C# 轨 `RebuildB1Probe` 重建 B1，再经 `SelfHostCliProbe` 重建 CLI 并刷新 `tools\cocoa-co\bootstrap\Cocoa.Cli.dll`。
- 验证：B1 = 502,784 B（ilverify 0）；bootstrap = 505,344 B（ilverify 0）；`FixpointProbe` B2==B1、`SelfHostCliProbe` cli==cli2、`SelfHostSelfTestProbe`（FAIL: 0）、`SdkInjectionProbe` 2/2、`tools\build-selfhost.cmd`（bootstrap=out=505,344 B，`sha256_equal=True`，退出 0）全部通过。同步更新各文档基线口径。

### 文档与目标重盘：C# 独立路线图 + 自举现状校正 🧭
- 新增 [`docs-dev/plan/CSharp独立实施计划.md`](docs-dev/plan/CSharp独立实施计划.md)：定义档 A（编译器/CLI/SDK/测试/native 脱离 `Cocoa.Cs`）与档 B（仓库零 C#，含 Avalonia IDE/Engine），给出 A1～A7 验收与 P0～P4 路线（P0 自举门禁修复 → P1 自举 CLI/SDK/`.coa` → P2 自举测试/语言 → P3 Native 自足 → P4 仓库零 C#）。
- 2026-12-17 重读全仓并实测 HEAD `17312a9d`：committed bootstrap 429,568 B（2026-11-25 `ba829cc5`）已过期；`tools\build-selfhost.cmd` 全量 121 个 `.co` 产出 507,904 B、SHA256 不一致，新产物 B1 运行报 `InvalidProgramException@IlMetadataBuilder.EmitTables`。纠正旧文档 `bootstrap=501760` 与“bootstrap 排除 5 文件”的混淆；`build-selfhost.ps1` 实际递归拼接全部 `.co`（含 NativeEmitter/LirToAssembler/X64Assembler/Interpreter/InterpreterBackend）。
- 同步文档：`README.md`、`docs-dev/README.md`、`docs-dev/开发计划.md`、`docs-dev/plan/自举实施计划.md`、`docs-dev/plan/工具链路线与已知限制.md`、`docs-dev/plan/编译器功能迁移实施计划.md`、`docs-dev/plan/未完成盘点.md`、`docs-dev/plan/语言特性对照表.md`、`docs-dev/plan/自举缺口分析.md`、`docs-dev/plan/类型系统架构改造.md`、`docs/ARCHITECTURE.md`、`docs/README.md`、`docs/快速上手.md`、`src/Cocoa.Co/README.md`、`AGENT.md`。

---

## 未发布（2026-11-18）

### C#/.co 功能同步（语言面批量增量）🔄
- **类型系统核心**：层1 `TypeRules`（转换分类/数值提升/可赋值性，16 用例差分对齐 C#）；层2 类型检查 `COC1008`（赋值）/`COC1009`（实参）/`COC1010`（return）+ 修复 4 个 InferTypeOfExpression 缺口（&&/||、<=/>= token 名、ToString、字符串拼接）；层3 重载决议（按 arity + ClassifyConversion 类型计分）。
- **控制流/模式**：switch 语句/表达式（解析期降级为 if-else 链/嵌套条件）；模式 arm is/关系(>)/not/and/or；throw 语句。
- **类型/反射**：enum 成员 i32 常量折叠、is 声明模式（`x is T v`）、typeof（类型名字符串折叠 Name/FullName/GetType/相等）、sizeof（基元字节数折叠）、is/as string 目标（BCL String TypeRef）。
- **checked/unchecked**：add.ovf/sub.ovf/mul.ovf opcode + 溢出抛 OverflowException（对齐 C# 轨基准）。
- **字符串方法**：Contains/StartsWith/EndsWith/ToUpper/ToLower/Trim/Replace/TrimStart/TrimEnd（BCL MemberRef）；修复 char 字面量发射（曾全部发成 \0）。
- **集合表达式**：`[a,b,c]` 降级数组创建 + 首元素类型推断（i32/string/bool/char）；修复数组初始化器 stelem（i32[] 原误用 Stelem_Ref）。
- **关键 bug 修复**：`MethodIndexBySignature` 数组越界（`&&` 不短路 + 边界守卫缺失）——曾隐藏 18 个提交的 differential 回归，现已全绿。
- **阻塞记录**：泛型最小闭环（IL/Evaluator 可用但 native emitter 热函数栈帧缺陷 ~50% stack overflow）、CoaFormat（需 SHA256+Bound Tree，约 3500 行）、native 自足（约 13000 行）、lock/yield（boxing NullRef / 状态机）、out var/DFA（热路径 native 风险）——均记录于 `docs-dev/plan/` 对应文档。
- 验证：全套 47/47 + differential 27/28（唯一失败 ManagedPeWriter 为基线既有）+ ilverify 0 + 快速 fixpoint 字节一致；详情见各提交。

---

## 未发布（2026-10-20）

### 自举：8/4 字节常量管线（i64/f64/f32 字面量 + 目标类型整形）🔧
- **`IlAssembler` 8/4 字节操作数管线**（阶段 A）：`_operandsHigh` + `EmitOperandWide(name, type, low, high, target)`；`AppendOperand` 对 InlineI8/InlineR 发「低 32 + 高 32」、ShortInlineR 发 4 字节（此前误发 8 字节，f32 操作数错位）；`StackDelta` 补 Ldc_I8/Ldc_R8/Ldc_R4 = +1（此前 0，Fat 头 MaxStack 少算）。
- **字面量宽度规则**（阶段 B/C）：`NumberToken` + l/L 后缀或超 i32 → `Ldc_I8`；`DoubleToken` + f/F → `Ldc_R4`；其余 `DoubleToken` → `Ldc_R8`（此前兜底一律 `ParseInt`+`Ldc_I4`，double 与 64 位整型被截成 32 位）。双精度十进制→位模式在纯 `.co` 内实现（`NumericLiteral.co`，不依赖 BCL `BitConverter`）：尾数(≤2^53)/10^k 精确配方 + 指数/尾数循环归一拆位。
- **目标类型整形**：`IlEmitter` 新增 `EmitExpressionAs`/`CoerceOnStack`/`SetReturnType`——声明/赋值/return 按目标类型补 `conv`，字面量宽度由 token 自身决定（与 C# 轨同构：`let a: i64 = 5` → `ldc.i4 5 + conv.i8`）；`ExprTypeOf` 字面量宽度规则与发射一致，类型名转换 `i32(x)` 返回目标类型（原实现返回实参类型，会重复补 conv）。
- **常量折叠**：`Value` 新增 `_bits`（double 位模式）+ `Bits()`——折叠后的发射走位模式、不经文本往返（规避区域设置逗号小数点）；`EvalConstant` 长整型不折叠（避免 i64→i32 截断）、f32 字面量不折叠（避免 `Ldc_R4` 退化 `Ldc_R8`）、double 二元/一元负号折叠。
- **`PeImage`**：4 处 `WriteI64` 常量显式 `i64(...)`（形参 i64 与 i32 字面量类型错配）。
- **`Binder`**：`IsPrimitiveTypeName` 补 f32/f64（否则自举 B1 编译含 `f64(x)` 的源报 "Function 'f64' doesn't exist"）；转换名白名单补 i64/f32/i8/i16/u8/u16/u32/u64。
- 测试：`IlAssemblerDifferentialTests` WideSequences 差分（5/-1/0x140000000/i64.MinValue/±0.0/1.0 R8/1.5f R4 + MaxStack）逐字节对齐 C#；`IlEmitterDifferentialTests` 补 i64/f64/f32 语料（i64 返回与局部、f64 折叠负号、f32 后缀）+ driver 补 SetVarTypes/SetReturnType；`BinderDifferentialTests` 补 f64/f32/i64 转换语料。
- **T5 形参类型整形**：`MetadataEncode.EncodeTypeHex` 补 Cocoa 规范名（`f32`/`r8`/`i8`/`i16`/`u16`/`u32`/`u64`，含修正 `u8`→0x05=byte——原 `u8→0x0b` 错）；`IlEmitter.ExprTypeOf` 补 `UnaryExpression` 分支（`-2147483648` 类型落空 → 二元加宽不触发）；`IlEmitter` 调用发射按被调方法形参类型 `CoerceOnStack`（新增 `SetMethodParamTypes`/`SetCurrentClassParamTypes` + `MethodParamTypeAt`/`CurClassParamTypeAt`，实参索引按非 token 计数）；`IlDriver` 构建顶层/当前类形参类型表（实例方法跳过隐藏 `this`，与 `MethodSig` 的 `skipThis` 口径一致）。
- **ilverify 11 → 0 清零**：`Corpus_EmitAndRun_FastSelfHost` 全量档通过 + 手动 `ilverify.exe` 输出 `exit=0`、`0 errors`（此前剩 5 条 f64 字面量 + 6 条长整型/PE i64 错配）。
- **B2==B1 fixpoint 仍成立**：慢档 `B1_Bootstrap_ReferenceEnd`（59m34s，646K 全量语料，stamp=HEAD）产 B1.dll 276992 B，与快速回路 `Corpus_EmitAndRun_FastSelfHost` 产 B2.fast.dll **字节级完全一致**（SHA256 `639DBE83…716E65F` 相同）。两条独立路径（C# 轨解释执行 vs Emit+CLR 原生执行）同源码产出相同字节，自举确定性/稳定性保持。注：`B2_Fixpoint_ViaSavedB1`（加载 B1 再编译的旧路径）仍失败于 `ERR:no functions`——该项目历史既有失败（它要求 B1 可运行，而 B1 的 script Main 传参与测试不符），fixpoint 判定一贯以快速回路字节比对为准（`d17d8e53`）。
- 文档：`docs-dev/plan/自举实施计划.md` 状态行、`docs-dev/plan/未完成盘点.md` 阶段 8 行同步。

---

### 自举收官：测试渐进迁移至 `.co` 套件（起步）🔧
- **基线修复**（`3bf8d5d7`）：`BinderGoldenTests.co` 15 个 `Symbol*Expected()` golden 串类型名同步为 Cocoa 规范名（`int`→`i32`/`double`→`f64`/`byte`→`u8`/`float`→`f32`/`ulong`→`u64`）——C# 轨 `918aab32` 改名后 `.co` 期望串未同步，双轨长期 FAIL:15 → FAIL:0。
- **迁移策略（保留 C# 原件）**：把 C# SelfHosting 测试逐一移植为 `.co` 测试组，但**保留原 C# 测试文件**作为 C# 轨独立基准/回退（用户 2026-11-17 定调"迁移不要删原来的"）。`/selfhost diff` 类差分测试天然是 oracle 交叉验证，全部保留。
- **已移植覆盖（C# 原件保留）**：`LexerPerformanceTests`（1 Fact）→ `LexerPerfTests.co` RunPerf + native perf 门禁；`MiniLexerTests`（6 Fact）→ `LexerSurfaceTests.co`（语料逐字同）+ 三轨；`CocoaAttributeBindTests`（2 InlineData）→ `AttributeFrameworkTests.co` CheckTestMarker/WithArgs；差分测试（11 类）全部保留作 oracle。
- **补齐 4 组 .co 测试**（C# 原件保留）：`FunctionReferenceTests.co`（方法组赋值 → CocoaFunctionReferenceProbe）、`ParserAttributeTests.co`（Parser 层 attribute dump → CocoaAttributeParseTests）、`ClassBinderTests.co`（class 字段/方法/this 成员绑定 → BinderClassProbeTests）、`CtorTests.co`（带参 ctor 功能级 → CtorParamProbe，反射级签名断言仍由 C# 原件保留）。均已在 `Main.co` 注册，四轨全绿。

---

### 编译器功能迁移：属性元数据三表 + 反射保真（缺口 #9）✅
- **Binder**：自动属性合成 get_/set_ 访问器方法（带 body 读写后备字段）+ 属性元数据表（name/type/owner/getter/setter 行）。
- **IlDriver**：属性类型 → PropertySignature blob；计算 PropertyMap/Property/MethodSemantics 行（TypeDef 行=ci+3，MethodDef 行按 ClassMethodRowOffset）；访问器方法加 SpecialName(0x0800) 标志。
- **IlMetadataBuilder**：加三张表——PropertyMap(0x15: Parent TypeDef + PropertyList)、Property(0x17: Flags + Name + Sig blob)、MethodSemantics(0x18: Semantics Getter=0x2/Setter=0x1 + Method + Association HasSemantics Property tag=1，按 Method 排序)；valid bit 21/23/24 + 行数 + 行体。
- **IlEmitter**：属性读 `obj.Prop` → get_Prop() callvirt；写 `obj.Prop = v` → set_Prop(v) callvirt（void 不留值）。
- **验证**：`PropertyProbe` 双测——读写 exit=42、`GetProperty("Value")` 反射可见（property found: Value）；两 DLL ilverify 0 errors；差分/四轨/全部探针 35/36（唯一失败已知基线）。

---

### 编译器功能迁移：属性读写最小闭环（缺口 #9）✅
- `Binder` BindClassDeclaration 加 PropertyDeclaration 分支：自动属性合成与属性同名的后备字段（读/写降级为 ldfld/stfld）。
- **验证**：`PropertyProbe` 端到端 exit=42（`b.Value = 42; return b.Value`）；ilverify 0 errors；差分/四轨/全部探针 34/35（唯一失败已知基线）。
- **限制**：最小形态=降级为字段，属性不作为元数据存在（反射无 PropertyInfo）；PropertyMap(0x15)/Property(0x17)/MethodSemantics(0x18) 三表 + get_/set_ 访问器方法为二期（反射保真）。

---

### 编译器功能迁移：is/as 表达式全链（缺口 #9）✅
- `Binder`：BuildBound 保留 IsExpression/AsExpression 节点（左操作数递归 bound）。
- `IlEmitter`：加 SetUserTypeDefTokens（类名→TypeDef token，IlDriver 用 ci+3 行号构造）；is → `expr + isinst T + ldnull + cgt.un`、as → `expr + isinst T`；无需新 ECMA 表。
- **验证**：`IsAsProbe` 端到端 exit=42（`Doc is Doc` / `Doc as Doc`）；ilverify 0 errors；差分/四轨/全部探针 33/34（唯一失败已知基线）。
- **范围**：最小形态=引用类型 is/as（用户类 TypeDef）；值类型/string 装箱 TypeRef、绑定期静态折叠为二期。

---

### 编译器功能迁移：out/ref 参数全链（缺口 #9 首项）✅
- `FunctionSymbol` 加 _paramIsOut/_paramIsRef + AddParameterByRef + ParamIsByRef(i)。
- `Binder`：BindFunction/BindClassMethod/BindClassConstructor 读 Parameter 的 OutKeyword/RefKeyword modifier 传入符号；加 GetFunctionParamIsByRef。
- `IlDriver`：MethodSig 对 byref 形参加 `byref:` 前缀（ELEMENT_TYPE_BYREF 0x10，复用现有 MetadataEncode byref 编码）；形参类型表/方法签名同步。
- `IlEmitter`：byref 实参发地址（ldloca/ldarga）；byref 形参读加 Ldind_I4、写用临时 local + Stind_I4（留值）；无需新 ECMA 表。
- **验证**：`ByRefProbe` 端到端 exit=42（ref 读写 + out 写）；ilverify 0 errors；差分/四轨/全部探针 32/33（唯一失败已知基线）。
- **范围**：最小形态 i32 byref + 局部变量/形参 lvalue；DFA 明确赋值、字段/数组元素 lvalue、BCL TryParse 接入为二期。

---

### 编译器功能迁移：函数值/方法组赋值全链（缺口 #4 核心）✅
- 最小形态 `i32(i32)`（Func`2<int,int>）方法组赋值 `let f = Add; f(41)` 全链打通。
- **Binder**：InferTypeOfExpression 对函数名返回 `fn:Ret:Param...` 标记 + HasFunctionValue 标志；CallExpression 检查识别函数值局部变量（不报 Function doesn't exist）。
- **IlDriver**：Func`2 TypeRef + TypeSpec（genericinst）+ .ctor(object,nint)/Invoke(!0):!1 MemberRef（Parent tag=4）注册；localSig 对 fn: 局部转 genericinst（ilverify 类型精度）。
- **IlEmitter**：方法组赋值 → `ldnull + ldftn + newobj Func::.ctor`；函数值间接调用 → `ldloc receiver + callvirt Invoke`；Ldftn StackDelta=+1。
- **验证**：`FunctionValueProbe` 端到端 exit=42 + ilverify 0 errors；差分/四轨/接口/异常 31/32（唯一失败已知基线）。
- **限制**：仅 `i32(i32)` 最小形态；void 返回（Action）、多参数、实例方法组、lambda 闭包待扩展。

---

### 编译器功能迁移：genericinst 类型编码（缺口 #4 前置）✅
- `MetadataEncode.EncodeTypeHex` 加 `genericinst:<defRow>|<arg1>|...` 分支：`0x15`(GENERICINST) + `0x12`(CLASS) + `CodedHex(defRow:1)` + `CompressedHex(argc)` + 递归实参；用 `|` 分隔避免与 `class:1:1` 的 `:` 冲突。
- `MetadataSignatureDifferentialTests` FieldCases 加 genericinst 用例 + ToIlType 分支（IlType.GenericInstance）——C# 期望 `06151205020802` 与 .co 输出逐字节一致。
- 8/8 验证（差分 + 四轨 + 接口/异常探针）。后续：DelegateShape（Func`/Action` 实例化）→ parser/Binder/IlEmitter 函数类型链。

---

### 编译器功能迁移：TypeSpec 表（缺口 #4 前置）✅
- `IlMetadataBuilder.co` 加 TypeSpec 表（0x1B）：字段 `_typeSpecSig` + 构造参数；valid bit 27（0x08000000）；行数按表号升序（StandAloneSig 后、Assembly 前）；行体单列 Signature blob（GetOrAddBlob）。
- MemberRef Parent coded 支持 tag=4（TypeSpec 父）：新增 `memberRefParentTag` 参数，空时默认 tag=1（TypeRef）。
- 差分用例 `SelfHosted_MetadataBuilder_TypeSpec_Matches_CShaApi`：Func`2&lt;Int32,Boolean&gt; GENERICINST + Invoke MemberRef（Parent=TypeSpec tag=4）——C# oracle 与 .co 注入五流逐字节一致；空 TypeSpec 时字节不变（现有用例无回归）。
- 四轨 + 接口/异常探针 7/7 全绿。后续：MetadataEncode.co 加 genericinst: → DelegateShape → parser/Binder/IlEmitter 函数类型链。

---

### 编译器功能迁移：try/catch/finally 全链（缺口 #2）✅
- 不依赖 TypeSpec（catch token 只取 TypeDef/TypeRef/String），纯增量（无 try 语料字节不变）。
- **基础设施**：`IlAssembler.co` 加 ExceptionClause（边界用指令槽，Assemble 时转字节偏移）+ ExceptionTableHex（节头 `(size<<8)|0x41` + 24B/子句）；`ManagedPeWriter.co` fat 头加 MoreSects(0x8) + 代码后写 EH 节（4 字节对齐）；`IlDriver.co` EmitBody 收集 EH 表 + RVA 累加含 EH 节。
- **绑定/发射**：`Binder.co` BuildBound 保留 TryStatement/CatchClause/FinallyClause + HasExceptionCatch 标志；`IlEmitter.co` TryStatement 分支（Leave/Endfinally + EH 子句，end Nop 回填 Leave）；`IlDriver.co` 末尾追加 System.Exception TypeRef + 设置 catch classToken。
- **验证**：`ExceptionHandlingProbe` 两条端到端——try/finally 返回 11、try/catch 除零捕获返回 42；ilverify 均 0 errors；快速回路 + 四轨 + 差分 22/23（唯一失败已知基线）。
- **限制**：catch 变量暂不绑定（异常对象 Pop 丢弃）——emitter 额外 local 被 localSig 标为 i32，存 Exception(ref) 会触发 StackUnexpected；待 localSig 支持 object 类型后开放。try/catch 内 `return` 需改用 Leave（CLR 不允许 handler 内 ret），当前测试程序用变量传递结果。

---

### 编译器功能迁移：接口分派全链（缺口 #1）✅
- **slice 1**（`af842f33`）：符号层 NamedTypeSymbol/FunctionSymbol 加接口/虚方法字段。
- **slice 2**（`ade6f4bb`）：绑定层——Binder 识别 interface 声明登记为类型、`extends` 解析接口实现关系、公开 IsInterface/GetInterfaceCount/FindTypeRow 查询；`InterfaceBindingTests.co`。
- **slice 3-4**：IL/元数据层——接口方法发 abstract flags（0x546）无 body/RVA；接口不生成 .ctor 行（ClassMethodRowOffset/行规划适配）；实现类方法标 virtual newslot（0x1C6）；`IlMetadataBuilder` 加 InterfaceImpl 表（0x09）+ 接口 TypeDef flags=0xA1；`ManagedPeWriter.Build` 支持按 MethodDef RVA 精确布局、abstract（RVA=0）方法跳过。
- **端到端验证**：`InterfaceDispatchProbe`（IL 轨）编译 `interface IReader + class Doc extends IReader` 产出物理 DLL，运行返回 42；ilverify 0 errors。差分 27/28（唯一失败 `ManagedPeWriterDifferentialTests` 为已知基线）。**待办**：重跑 60 分钟 fixpoint。

---

### 编译器功能迁移：诊断错误码体系（缺口 #6）✅
- `.co` Binder 新增 `_diagCodes` 并行数组 + `ReportErrorWithCode(message, code)` + 公开 `DiagnosticCode(index)`；码不进诊断字符串（对齐 C# `Diagnostic.Code` 设计），保持自举双后端逐字节差分与 CLI 输出稳定。
- 4 类主要错误补码：未定义类型 `COC1001`、未定义函数 `COC1002`、未定义变量 `COC1003`、重复声明 `COC1004`（对应 C# `DiagnosticBag`）。
- `DiagnosticCodeTests.co` 4 例验证码登记；Binder 差分 9/9 + 四轨全绿。`--nowarn` 留待 CLI 命令面缺口一并实现。
- 计划：`docs-dev/plan/编译器功能迁移实施计划.md`（8 缺口分解 + 执行原则）。
- **IL 后端轨增强**：`CocoaCoSelfHostedTests` 新增 `CocoaTests_SourceCompiled_Il_ExitZero`——把整个 `.co` 测试套件经 C# 轨 `Compilation.Emit` 发射为 IL、CLR 原生执行 Main、断言 `FAIL:0`（与 `Corpus_EmitAndRun_FastSelfHost` 同构），补齐 Evaluator/Native 之外的第三条后端轨，使 `.co` 套件覆盖 IL 发射器，解锁有 IL 覆盖需求的 C# 类迁移退休。
- **修复 IL 轨暴露的 C# 轨 `IlEmitter` bug**：整数→string 转换的装箱类型映射漏了 `Int32`/`UInt8`（错误落到默认 `System.UInt64`），使 `string(-5)` 在 IL 后端得到 `18446744073709551611`（u64 的 -5）；补全映射（`Int32`→`System.Int32`、`UInt8`→`System.Byte`）。四轨全绿（Evaluator/Native/IL/Perf）+ `IlEmitterDifferentialTests` 通过。

---

### 语言特性：`in` 参数（C# 7.2，只读传值）+ `ParameterSymbol` this/只读解耦 ✅
- **`in a: i32` 只读传值参数**：`ParseParameter` 识别 `InKeyword` → `ParameterSymbol.IsReadOnly` 注入——值拷贝 ABI 零发射改动；绑定期禁止对 in 参数赋值（COC1006 只读）、禁止作 out/ref 实参（byref 绑定检查）；调用位零改动。
- **`ParameterSymbol.IsThisParameter` 与 `IsReadOnly` 解耦**（此前 `IsThisParameter ⇒ IsReadOnly` 别名）：this 恒只读但 in 参数不误判 this（facade 实例判定/方法 arity/`.coa` 序列化不再错乱）。
- **`.coa` 序列化 `in:` 往返**：参数修饰符字段加 `in:`（写/读双侧），消费库 in 参数保持只读。
- 测试：`InParamThreeBackendTests` 8 例（Evaluator / IL(net9.0) / Native x64+x86 e2e + 赋值负例 + out/ref 实参负例 + `.coa` round-trip 只读保持）。
- 文档：语法手册关键字表 + §30.4；对照表 #20c ✅；未完成盘点 in 项 ✅。

---

### 语言特性：`in` 只读传值参数（C# 7.2）✅
- **`in a: i32`**（参数修饰符在名前，同 out/ref）：只读传值——方法体可读不可写，赋值/作 out-ref 实参绑定期报只读诊断（复用 `VariableSymbol.IsReadOnly`）；调用位零改动（普通传值），ABI 零发射改动。
- **`ParameterSymbol.IsThisParameter` 与 `IsReadOnly` 解耦**（ef46e649）：this 恒只读但独立 `_isThis` 字段；非 this 只读参数（in）不再误判为 this——facade 实例判定/方法 arity/`.coa` 序列化语义保持。
- **`.coa` 往返**：参数修饰符字段扩展 `in:`（写侧/读侧），in 参数跨库保持只读。
- 测试：`InParamThreeBackendTests` 8 例（Evaluator/IL/native x64+x86 e2e 输出 3 + 赋值负例 + out/ref 实参负例 ×2 + `.coa` round-trip 只读/非 this 断言）。
- 文档：语法手册关键字表 + §30.4 in 语义行；对照表 #20c ⬜→✅；未完成盘点后置语言件翻转。

### native-s1 加固：陷阱错误径 ABI 对齐 + x86 拆分 .reloc 修复 ✅
- **陷阱路径行为等价门禁**：新增 `TrapPathSplitTests`（10 例）——除零（i32/i64/u64）、取余、栈溢出在「内联 vs 全拆分（System.Core.Native.dll）」双形态 × x64/x86 下退出码与输出全等（此前 `NativeSplitDifferentialTests` 源码未真实触发陷阱点）。
- **发现并修复 x86 拆分真实缺陷**（拆分工作此前仅 x64 验证）：x86 共享库 `System.Core.Native.dll` 首选基址 0x400000 与 exe 冲突 → 加载器异地加载，而 `.reloc` 仅含 `.data` 指针槽 → 代码内绝对引用（`lea`/`call*`/`jmp*` disp32）跳旧 base → 任何 x86 split 产物首调即 0xC0000005。
- **修复**：x86 汇编器把 `.text` 内绝对引用登记为 `CodeAbsoluteFixups`（MovRip/LeaRip/CallRip/JmpRip/MovssRip/MovsdRip 6 站点）；`PeFileWriter` 对 pe32 产物补发代码侧 HIGHLOW reloc（`BuildRelocBlob` 改收绝对 RVA、按 4K 页跨节分组）；exe 路径不启用（非 ASLR 固定基址，黄金字节不变）、x64 门控忽略（RIP 相对无重定位需求）。
- **回归门禁扩展**：TrapPathSplitTests 新增真实 System.Core 全拆分（linkCoaDynamically+splitRuntime）x86 除零门禁（真实库 `Cocoa_Rt_div_by_zero` 落入）；`CocoaBuildCliTests` 新增 `Build_Project_X86_Native_SharedSystemLibrary_Runs`（SharedSystemLibrary=true + `--platform x86` CLI e2e：exe 变小、`System.Core.Native.dll` 部署、运行 5.5/ab 输出）——x86 拆分重定位修复的端到端兑现。
- 回归：CodeGen 1086 / Integration 287 / CodeAnalysis 2007 / Engine 40 全绿；全解决方案构建 0 警告 0 错误；`WindowsBytesInvariant` x64 exe golden 不动。

### CocoaEngine：`Call` 支持类静态方法 ✅
- **`engine.Call("ClassName.method", args)` / `"Namespace.Class.method"`**——查找面从顶层函数扩至类静态方法：Interpreter 走 `Compilation.EvaluateFunction` 链上按类型 `FullName`/裸 `Name` 匹配（`IsStatic` 且非构造器）；IlEmit 走 `IlEmitSession.Call` 反射（顶层 `<CocoaTopLevel>` 优先 → 程序集用户类型 `SafeAssemblyTypes` 兜反射基类加载失败）。
- **重载消解**：类静态方法多重重载按**实参元数过滤 + 精确 CLR 类型匹配打分**（对齐解释器 `CoerceArgument`「优先精确」语义；IlEmit 同规则经 `ResolveStaticMethod`，顺带消除 `Type.GetMethod(name)` 对重载的 `AmbiguousMatchException`）。
- **`CallInstance(receiver, "Class.Method", args)`**（同批）：类**实例方法**调用——接收者（`GetGlobal`/静态工厂返回值）绑定方法体 `this`（Interpreter 经 `_thisStack`，IlEmit 反射 Invoke 实例）；重载消解同 `Call`；实例字段跨调用保持状态。
- **`CallInstance(receiver, "Class.Method", args)`**（同批）：类**实例方法**调用——接收者（`GetGlobal`/静态工厂返回值）绑定方法体 `this`（Interpreter 经 `_thisStack`，IlEmit 反射 Invoke 实例）；重载消解同 `Call`；实例字段跨调用保持状态。
- **`DoFile(path)`**（同批）：读文件走 `DoString` 语义（Lua `luaL_dofile` 等价）；文件层错误抛宿主异常，编译错误照返诊断；与 `DoString` 共享 submission 链。
- 测试：Engine 新增 19 例（Call 限定名/命名空间/裸类名/未知/按类型/按元数重载 × 双后端 + CallInstance 实例调用/空接收者/未知方法 × 双后端 + DoFile 文件执行/缺文件异常 × 双后端）。文档 `docs/嵌入式引擎API.md` §1/§3.1/§4/§6/§12 同步。

---

## 未发布（2026-10-19）

### AV/分析器白面：native 产物更像标准编译器输出 + COFF 调试符号 ✅
- **Rich 头**：DOS stub 后嵌入标准 Rich 头（DanS + checksum + XOR 条目 + Rich + key，自定义产品/构建 ID），`e_lfanew=0x100`——DIE 识别为 "Linker: Microsoft Linker"；仅 PeObjectWriter（native），不碰 PeImageBuilder（自举差分不动）。
- **导入表自包含 `.idata`**：descriptors + INT + hint/name + 内嵌 IAT 同处 `.idata`；`dir1`/`dir12`/`FirstThunk` 全部落 `.idata`（此前 fake-IAT 槽散布 `.data`，IDA 报 "imports destroyed"）。IAT 保留镜像 INT 初值——实测 Windows 加载器对 0 槽按 bound-import 跳过回填（`.data`/`.idata` 均 26/26 崩 0xC0000005），此为加载器硬性要求。
- **节序**：`.cocoa` 置于末位（.text/.data/.idata/.reloc/.rsrc/.cocoa）。
- **SelfIntrospect 弱化**：读 data 段回填的 `.cocoa` 元数据指针判非零，不再 GetModuleHandleW/遍历自身镜像（删 `GetModuleHandleW` 导入 + Linux `/proc/self/exe` 自省）。
- **默认图标内嵌**：`resources/EXE.ico` 作为 EmbeddedResource 编进 Cocoa.Build.dll——未配置任何图标文件的可执行产物自动内嵌默认图标，无需 `EXE.ico` 在盘。优先级不变：`<ApplicationIcon>` → 工程目录 `EXE.ico` → 仓库 `resources/EXE.ico` → 内嵌默认。
- **版本元数据缺省值**：未配 `Description` 时 `FileDescription` 回落 `AssemblyName`（右键属性「详细信息」页不再只有版本号）。
- **共享运行库部署修复**：`-o` 指定输出路径时 `System.Core.Native.dll`/CopyLocal/Content 一律部署到实际产物目录——修复共享形态 exe 与依赖分家导致的 0xC0000135（此前表现为"main 返回值退出码不对"）。
- **移除 Debug/RSDS**：不再广告不存在的 `<模块>.pdb`（消除工具 "failed to load pdb info" 告警）。
- **COFF 调试符号表**：native 产物追加 COFF 符号表（函数符号名 → RVA + 源文件/行号，`PointerToSymbolTable`/`NumberOfSymbols` 回填）——IDA/dumpbin/WinDbg 直接读函数符号与行号，**无 PDB 文件依赖**。新增 `CoffSymbolTableBuilder`；COFF 行号为函数入口粒度。
- **原生 PDB 7.0（native 产物）**：新增 `PdbWriter`——自写 MSF 容器 + DS/TPI/DBI/IPI + CodeView 符号流（`S_OBJNAME`/`S_GPROC32`/`S_END` + **`S_LINES` 行号表**：段内偏移 + 语句行，file id=0 单文件），`<模块>.pdb` 旁置 + exe 重加 Debug/RSDS 指向真实 .pdb（GUID 与 PDB 的 DS 流一致）。IDA/WinDbg 可加载函数符号与行号。
- **Portable PDB（IL 产物）**：`Compilation.Emit` 经 `System.Reflection.Metadata.PortablePdbBuilder` 旁置便携 `.pdb`（Module MVID 取产物、Document + MethodDebugInformation 表）——dotnet/VS 调试器可加载。**语句级序列点**：发射期在 `EmitStatement` 捕获（语句首个指令下标 + 源文件/行），`Assemble()` 后换算 IL 字节偏移；序列点 blob 手编（net9.0 SRM 无 `SequencePointEncoder`，格式对齐 `SequencePointCollection` 解码器，SRM 读取器回读验证）。
- 测试：新增 Rich 头反解、`.idata` 自包含结构、内嵌图标（RT_GROUP_ICON）、COFF 符号表回读/产物断言、原生 PDB MSF/符号流回读、Portable PDB 读取器回读、版本元数据缺省值测试；`WindowsBytesInvariant` 黄金值重采集。全量 CodeGen 1076 / Integration 287 / Engine 32 绿。

---

## 未发布（2026-10-16）

### 跨平台：import 按目标 OS 区分（对称门禁 + 条件选源）✅
- **对称门禁**：windows 目标编译期拒绝 Linux 动态库（`.so`/libc/libm）extern——`import libc` 在 Windows 立即报「windows 目标不支持 extern .so 库」，杜绝运行期 `LoadLibrary` 坏 exe（镜像 linux 目标对非 shim Windows DLL 的既有拒绝；`NativeBackend.TryValidate`）。
- **`$(TargetOS)` 条件变量修通**：① `--os` 覆盖路径注入改为小写（此前 PascalCase "Linux" 致 `'$(TargetOS)'=='linux'` 失配）；② `ConditionEvaluator` 支持带引号属性引用 `'$(X)'`（此前只当字面量，文档写法恒假）；③ 未声明时缺省注入 `$(TargetOS)=windows` 供条件引用；④ CLI/`.user` 覆盖在无条件属性组后重放（修复「项目无条件 `<TargetOS>` 压掉 `--os`」的优先级缺陷）。
- **跨平台选源模式**：同一工程按 `<ItemGroup Condition="$(TargetOS)=='linux'">` 引入各平台 `import` 声明——`partial class` 门面（`Platform.Pid()`）+ `extern(entry=…)` 别名绑定平台真实导出（`GetCurrentProcessId`/`getpid`）；`--os` 驱动 `ProjectBuilder` 重载重求值条件源；互斥导入不同批进绑定、不触发对称门禁。
- **样例**：`samples/Samples/Linux/CrossPlatform`（同一 `main.co` 双端构建：linux→ELF+WSL `Pid()>0` / windows→PE+本机 `Pid()>0`）。
- 测试：`WindowsTarget_SoImport_IsRejected` + `Condition_TargetOs_SelectsPlatformSource_BothDrivingPaths`（两驱动路径×两种属性写法）+ `ConditionalPlatformSourceTests`（双端构建 ELF/PE + 对称门禁负例）。

---

## 未发布（2026-10-16）

### 跨平台：Linux native 后端（T0-T3 + N3/N4 动态链接与互操作面）✅
- **目标模型（T0）**：`TargetTriple` 单一事实源（删双 OS 枚举）+ `.coproj` 校验矩阵（`Backend` 三分 native/managed-fx/managed-net、四维 `IlTarget`、`TargetOS`/`Arch` 组内校验），设计定稿见 [`coproj目标属性设计.md`](docs-dev/plan/coproj目标属性设计.md)。
- **ABI 去平台化（T1/T2）**：`IAbiDescriptor`（WinX64/WinX86/SysVAmd64）+ `PlatformDllResolver`，kernel32 内联收口；`IObjectWriter` 接口 + `PeObjectWriter`（CheckSum 真算 + TimeDateStamp）。
- **最小可执行 ELF（T3.3 ~ T3/N2）**：`ElfObjectWriter`（ET_EXEC 非 PIE）→ SysV 运行时薄层（裸 syscall：控制台 UTF-8 链/堆 mmap/input/ReadKey raw-mode/文件/env/argv/进程/clock）→ `cocoa build --os linux` → `cocoa inspect` ELF 内嵌 `.cocoa` 元数据节（N5）+ Linux SHA-256 纯 LIR + SelfIntrospect（N5b）→ GuessNumber 跨平台（kernel32 extern shim 四符号映射）。
- **glibc 动态链接（N3）**：`.so` 导入打通——`DT_NEEDED` + `R_X86_64_GLOB_DAT` 数据段 IAT 槽（等价 Windows IAT）；`import libc { ... }` 可调真实 C 函数；`ldd` 解析 libc.so.6；验证器 `tools/verify-linux-wsl.ps1`（免 VM）。
- **extern 互操作面（N4，本批）**：① extern **string 实参**在 Linux 编组为 NUL 结尾 UTF-8 `char*`（`ExternUtf8Ptr0-3`，Windows 侧 `ExternWidePtr0-3` LPCWSTR 保持）；② extern **f64/f32 参数与返回**经 xmm 寄存器（SysV xmm0-7 / Win64 xmm0-3 同步修复，`IAbiDescriptor.FloatArgRegisterCount` + `EmitSysCall` 类型独立寄存器计数 + XMM0 返回）；③ 签名自检 x64 放行浮点（x86 仍拒）。
- **样本/门禁**：`samples/Samples/Linux/{LibcInterop,LibmMath}`（WSL 实机 `puts`/`strlen`/`getpid`/`fflush` + `sqrt`/`pow`/`sin` 通过）；`LinuxEmitE2eTests` string/f64 extern 结构断言 + `X64AssemblerEncodingTests` MOVD/PINSRD 字节断言 + `RuntimePrimitiveCoverageTests` 覆盖 Linux；Cocoa.Tests 全量（CodeAnalysis 1999 + CodeGen 1025 + Compiler 309）通过，Windows `.text`/`.data` 黄金字节不变。

---

## 未发布（2026-10-14）

### 编译器：native 产物 PE 版本资源（.rsrc VS_VERSIONINFO）+ 资源读取器修正
- **版本资源嵌入**：`.coproj` 元数据（Company/Product/FileVersion/AssemblyVersion/Description/Copyright）→ `PeVersionInfo` → `VersionResourceBuilder` 生成 `VS_VERSIONINFO` 资源 blob（VS_FIXEDFILEINFO + StringFileInfo/040904b0/StringTable，含 CompanyName/FileDescription/FileVersion/InternalName/OriginalFilename/ProductName/ProductVersion/LegalCopyright），经 `PeFileWriter` 布局 `.rsrc` 节并注册 Resource 数据目录（index 2）。
- **PE 注入链**：`Compilation.EmitNative` 增可选 `versionInfo` 参数（向后兼容），`NativeBackend` → `NativeCodeEmitter` → `PeFileWriter` 穿透；`ProjectBuilder.BuildPeVersionInfo` 从项目元数据构造。
- **资源目录读取器修正**：`PeResourceTable` 目录项偏移对齐 PE 规范（相对 `IMAGE_DIRECTORY_ENTRY_RESOURCE` 根，先前误用相对父目录）；叶子层判定放宽。
- 收益：native 产物携带合法版本信息，规避杀软（360 等）对无资源裸 PE 的启发式误报；IDA 不再将之手写布局误判为加壳压缩。
- 验证：新增 `VersionResource_Embedded_VsVersionInfo` 测试（x64/x86 双平台：Resource 目录树展开 + VS_VERSION_INFO 键 + 版本字符串 + e2e 运行）；全量回归 3291 通过。

---

### 编译器：IL 产物程序集版本信息（Assembly 版本 + 程序集级 CustomAttribute）
- **程序集版本 + 元数据属性**：`.coproj` 元数据（AssemblyVersion/FileVersion/Company/Product/Description/Copyright）→ `PeVersionInfo` → IL 产物 Assembly 表 Version 字段 + `AssemblyVersionAttribute`/`AssemblyFileVersionAttribute`/`AssemblyCompanyAttribute`/`AssemblyProductAttribute`/`AssemblyDescriptionAttribute`/`AssemblyCopyrightAttribute` 六个程序集级 CustomAttribute（右键「属性 → 详细信息」可见）。
- **CustomAttribute blob 编码修正（对照 System.Private.CoreLib 反编译）**：值类型 FixedArg 为裸值（bool 1B / int32 4B / char 2B / f64 8B，无 ELEMENT_TYPE 前缀——类型由 ctor 签名提供）；string 为 SerString（压缩长度 + UTF-8，无尾 null）；blob 末尾统一追加 numNamed=0（GetI2 的 2 字节）。既有 `EncodeDebuggableAttributeBlob` 误带 `0x02` 前缀 + 缺 numNamed，导致整批 Assembly 属性反射解析崩溃——修正为 `01 00 01 01 00 00`（逐字节对照 csc）。
- **自举侧同步**：`MetadataEncode.co` 的 `AttributeBlobHex`/`DebuggableBlobHex` 对齐新编码，string 改 UTF-8（`Utf8Blob`）；差分测试验证 C# 侧与自举侧一致。
- 验证：新增 `IlAssemblyVersionMetadataTests`（反射读 Assembly 版本 + 6 个属性值）；`MetadataEncodeDifferential` 通过。

---

### 编译器：exe 图标 / 通用资源 / 内嵌资源（双后端）
- **通用 .rsrc 构建器**：新增 `PeResourceData` + `ResourceSectionBuilder`——把多条资源（RT_VERSION / RT_ICON / RT_GROUP_ICON / RT_RCDATA 等）组装为三层资源目录树 + 叶子数据，替代只支持单一 RT_VERSION 的旧实现；`PeFileWriter` 按 DataEntry 偏移列表逐个回填 `.rsrc` 节 RVA。`VersionResourceBuilder` 重构为复用该构建器。
- **exe 图标**：`ApplicationIcon`（`.coproj`，此前预留未消费）→ `IconResourceBuilder` 解析 `.ico`（ICONDIR）→ `RT_GROUP_ICON` + `RT_ICON[]` 嵌入 native `.rsrc`；dotnet 产物经 `ManagedPEWriter` 追加 `.rsrc` 节（win32 图标资源）。
- **通用资源**：`<Resource Include="...">` → `RT_RCDATA` 嵌入 `.rsrc`（native 与 dotnet 产物）。
- **内嵌资源**：`<EmbeddedResource Include="...">` → IL 产物 `ManifestResource` 表 + CLR Resources 目录（`u32` 长度前缀 + 数据，8 字节对齐；COR 头 Resources RVA/Size 指向），运行时 `Assembly.GetManifestResourceStream(文件名)` 读取。
- **ManifestResource 表列序修正（对照 System.Reflection.Metadata 源码）**：行布局 `Offset(u32) + Flags(u32) + Name(#Strings) + Implementation(coded)`；`Implementation` coded index 宽按 File/AssemblyRef/ExportedType 行数判定（本实现恒 2 字节）。
- **资源管线贯通**：`PeResourceOptions`（Core 侧载体：版本 + 图标路径 + RT_RCDATA + 内嵌资源）→ `Compilation.Emit`/`EmitNative` 可选参数 → 双后端；`ProjectBuilder.BuildResourceOptions` 从 `.coproj` 组装。
- 验证：新增 `ResourceEmitTests`（native 图标树/RT_RCDATA 字节级、IL 内嵌资源 `GetManifestResourceStream` 读取回写）5 项；主套件全量 3297 通过；SelfHosting 既有失败（自举 binder `Type 'i32' doesn't exist`）与本增量无关（基线复现确认）。

---

### IDE：VS/dotnet 风格发布布局（编译器 `./Compiler` + SDK `./SDK`）
- **独立发布布局**：`tools/publish-ide.ps1` 把 `Cocoa.IDE` 发布为三件套——宿主 exe + `Compiler\`（编译器程序集 `Cocoa.*.dll`，排除 `Cocoa.IDE.dll`）+ `SDK\`（系统库 `System*.coa`），对齐 dotnet `host + sdk/` 与 VS 安装目录形态。
- **编译器运行时加载**：`Program.cs` 注册 `AssemblyLoadContext.Default.Resolving` 钩子，启动时从 `./Compiler` 按名加载 `Cocoa.*` 编译器程序集；目录缺失（开发期）回退默认 BaseDirectory 解析——不破坏 `dotnet build` 直接运行。
- **SDK 目录发现**：`SystemLibrary.ResolveStdlibDirectory` 解析优先级 `COCOA_SDK` env → `./SDK`（exe 相对）→ `COCOA_STDLIB` env → 祖先 `libs/` → `AppContext.BaseDirectory`；`COCOA_STDLIB` 单文件形态与 `libs/` 兜底保持向后兼容。
- 验证：发布脚本产出正确布局（host/Compiler/SDK），发布产物 `Cocoa.IDE.exe` 成功启动；新增 `Cod_SystemLibrary_Discovers_From_CocoaSdk` 测试（COCOA_SDK 优先于 COCOA_STDLIB）；编译器全量回归通过。

---

### IDE：文档大纲面板 + 补全关键字补齐 + 语义服务对齐
- **文档大纲面板**（VS 风格）：右侧栏改 TabControl「属性 / 大纲」。`DocumentOutlineProvider` 遍历语法树生成符号树（顶层函数/类/接口/枚举/命名空间 → 成员函数/属性/字段/事件/枚举值），随活动标签与内容实时刷新；单击条目跳转到声明行。纯语法树实现，与语义着色/补全同走编译器管线。
- **补全关键字列表**与 `SyntaxFacts.GetKeywordKind` 全集对齐：补 `and`/`or`/`not`（逻辑模式）、`yield`、`with`、`init`/`required`/`file`/`global`（C# 批次）、`operator`/`implicit`/`explicit`（运算符重载）、`params`、`nameof`、`lock`、`checked`/`unchecked`、`typeof`/`sizeof`、`field`；`record` 为上下文标识符（非语法关键字）不加，与分类器一致。
- **构建修复**：语义服务三文件补 `using Cocoa.CodeAnalysis.Bound`（`BoundVariableDeclaration` 命名空间）；`PropertiesViewModel` 移除已删的 `CocoaProjectFile.Language` 显示（去 C# 方言后语言恒为 Cocoa）。
- 语义着色基于编译器 `Classifier`、Hover/补全走 `SemanticModel`——自动反映列表模式 `..rest`/反射面（GetMethods/GetMethod/HasMethod）/主构造函数/可空标注等最新特性。
- IDE 构建 0 警告 0 错误；全量回归 3288 通过。

---

### 文档：彻底清除 C# 方言残留（去 C# 方言收尾）
- **§44 改「Cocoa 语法速查」**：删掉全部 C# 拼写列（成员/参数/局部变量/接口成员对照），仅保留 Cocoa 写法；`§44.7` 删 `.cs` 示例、`§44.8/§44.9` 删 C# 列。
- **§45 折叠为历史说明**：删掉 P1-P7 C# 式写法规表（`public int X`/`static Foo()` 等），保留「去 C# 方言前历史批次」定位，指明沿用至今的 Cocoa 拼写（表达式体/静态构造/foreach/switch/多接口/const）；索引器（6e-M24）说明保留。
- **§46 清空正文**：仅留「已删除」状态行（原 46.1-46.6 的 `.cs` 扩展名分派/严格规则/共享特性/入口/使用/子集边界全部移除）。
- **§47.1 类型词汇**删 C# 方言列（`sbyte`/`byte`/`int`/…），仅留 CO 简写。
- 正文散布的 C# 式残留同步清除：`§10.6.2` C# 风格 for（标已删除）、`§11.1.1` 顶层函数拼写（删 .cs 例）、自动属性/构造函数/delegate/事件/静态构造/using 分号/文件作用域命名空间/out-ref 声明（均删 C# 对照，保留 Cocoa 写法）；`项目格式规范.md` Source 项去 `.cs`；`标准库API参考.md` 基元别名去 `.cs`；文档基准/版本脚注改「C# 语法家族，单一 Cocoa 拼写」。
- 历史日期横幅（2026-08-20~22、2026-09-13）与 ARCHITECTURE 去方言记录保留原样。

---

### 语言特性：列表模式切片变量 `..rest` ✅
- **`[p1, ..rest, p3]` 切片变量绑定**（C# 11 slice designator）：模式匹配成功时把中段（`..` 吞掉的元素）绑定为新数组 `rest`。语法解析早已收 `..rest`（`RangeExpressionSyntax.Right`），本批补上绑定语义。
- **实现零新增发射**：复用既有惰性三元（三端短路）+ `CopyRange` 合成调用（三端已有 Array.Copy/SliceArray）+ 赋值节点。因三端 `&&` 均为急切求值，切片副作用不能挂布尔链尾（长度不足时 count 为负 → 越界），用 `cond ? (rest = CopyRange(...)) != null : false` 隔离——仅匹配时求值切片。
- 长度不足不匹配时切片不求值（惰性短路），rest 保持默认；`[..rest]` 绑定整数组、`[1, ..rest]` 绑定尾部、`[..rest, 3]` 绑定头部之外。
- IL 端 `CollectExpressionLocals` 补 `BoundAssignmentExpression`（表达式内引入的 rest 局部占槽，对齐声明模式变量）。
- 测试：`PatternDeclarationThreeBackendTests.ListRest_*` 4 例（Evaluator/IL/native 端到端 + 长度不足不越界）；全量回归 3288 通过。

---

### 语言特性：反射面子集补 `System.Type.GetMethods()` ✅
- **`Type.GetMethods(): string[]`**——宿主反射面的方法名投影。解释器（CLR `Type.GetMethods(BindingFlags.Instance|Public|NonPublic|Static)`）与 IL（`callvirt GetMethods` + 名字循环投影到 `string[]`）两端闭环；native 无宿主类型表（Type 值为 vtable 记录指针）登记为覆盖缺口，`EvaluatorTypeInfo`（用户类）返回空数组。
- **元数据签名登记修复**：`ResolveMethodRef` 对返回/参数类型补 `RegisterSignatureTypeRef`（含 SzArray 元素），`ResolveClassType` 递归重解析数组元素——否则数组元素（如 `MethodInfo`）保留 reader 的 null-scope TypeRef，写出 ResolutionScope=0（当前模块），CLR 无法匹配成员签名（`MissingMethodException`）。
- **解释器 `typeof` 对齐**：`ClrTypeOf` 按 `SpecialType` 把 Cocoa 物理简写（`i32`/`f64`/...）映射宿主类型——此前 `typeof(i32)` 落到 `typeof(object)`，系解释器与 IL 的行为分叉。
- **`HasMethod(name): bool` / `GetMethod(name): string`**（本批追加）：精确名存在性检查 / 规范名取回（未命中 `false`/`""`）。实现走 `GetMethods` 名字数组 + `Array.IndexOf` 扫描——直调 BCL `Type.GetMethod(string, flags)` 对重载/继承方法抛 `AmbiguousMatchException`（Int32.ToString 多重重载实证），扫描与既有 GetMethods 同素材、歧义安全。IL 端投影循环抽取为共享 helper（三 case 复用）；native 同为覆盖缺口。
- 测试：`RemainingFeatureProbe.Reflection_GetMethods_*` 3 例 + `Reflection_GetMethodHasMethod_*` 3 例；全量回归 3283 通过。

---

## 未发布（2026-10-08）

### 语言特性：`with` + `init` + `required` + `global using`（C# 9/10/11 批次）✅
- **`p with { 字段 = 值, ... }`**：语法（`WithKeyword`/`WithExpression` + 后缀解析）+ 绑定——**脱糖为位置参数构造器调用**（未覆盖字段原值透传，零新 Bound 节点、三后端零发射改动）。
- 接收者限定无副作用引用表达式（变量/参数/this/字段访问，避免重复求值）；赋值目标须为 record 位置字段（否则绑定诊断）；非位置参数 record 明确报错。
- **`init` 访问器**：`property X: int { get init }`——语法（`InitKeyword`）+ 绑定（`set_X` 标记 `IsInitAccessor`）+ 强制（仅所属类构造上下文可赋值，`_function.IsConstructor` 判定，非构造赋值报诊断）；发射复用 setter 管线零改动。
- **`required` 成员**：`required field/property`（`RequiredKeyword` 修饰符）——绑定标记 `IsRequired`；构造体绑定完成后按名收集赋值，缺省报诊断「required 成员 'X' 必须由构造器赋值」（BuildFunctionBody 钩子）。
- **`global using`（C# 10）✅**：`global using System`——语法（`GlobalKeyword` + using 修饰符、绿节点工厂、`IsGlobal`）；本编译器全局作用域已跨文件聚合 using，语义等价普通顶层 using。
- **`file` 类型（C# 11）✅**：`file class Foo`——语法（`FileKeyword` 修饰符）+ 绑定（`IsFileScoped`）+ 类型解析跨树过滤（`LookupType` 检查当前函数/类的声明树与目标树，跨文件不可见视为未定义）；三后端零发射改动。
- 测试：`WithExpressionThreeBackendTests` 6 例 + `InitAccessorThreeBackendTests` 5 例 + `RequiredMemberThreeBackendTests` 5 例 + `GlobalUsingThreeBackendTests` 5 例 + `FileScopedTypeThreeBackendTests` 6 例（各 Evaluator / IL(net9.0) / Native(x86+x64) 端到端 + 绑定形态/负例）。定向回归 810+128 通过。
- **显式接口实现诊断**：`function IReader.Read()` 解析已支持，但运行时分派需 IL MethodImpl 槽 + native 接口槽——加清晰编译期诊断「运行时分派尚未实现」，杜绝「编译通过 → 运行时 TypeLoadException」；排期改后置（见对照表 §7 #12）。

---

## 未发布（2026-10-08）

### 编译器质量：D3 诊断码（`Diagnostic.Code` + `--nowarn` 过滤）✅
- **`Diagnostic.Code`**（COC1001+）：首梯队 6 错误码——未定义类型 COC1001 / 未定义函数 COC1002 / 未定义变量 COC1003 / 已声明 COC1004 / 元数不匹配 COC1005 / 只读赋值 COC1006 + 警告码 COC2001（using 未解析）；`DiagnosticBag.ReportError/ReportWarning` 可选 code 参数。
- **`DiagnosticExtensions.ApplyNowarn`**：按码过滤压制警告（保留全部错误）。
- **CLI `--nowarn:<codes>`** 接线：直接编译与 `.coa` 部署路径（`--nowarn:COC2001` 实测压制 using 未解析警告）。
- **关键约束**：`ToString()` 保持 Message（不含码）——保护自举双后端诊断逐字节差分（M9-a4）与 CLI 输出稳定；码作独立元数据，CLI 输出加码镜像自举侧后再做。
- 测试 `DiagnosticCodeTests` 6 例（各码赋值 + ToString 不变 + ApplyNowarn 过滤）。
- 文档：语义债务 D3 状态翻转；其余 ~80 个 Report 方法按需渐进补码。

---

## 未发布（2026-10-08）

### 语言特性：集合表达式（C# 12）+ D1 复核销账 ✅
- **`[1, 2, 3]` / `[..[10, 20], 4]`**：新 `CollectionExpression` 语法节点 + primary 解析 + 绿节点工厂——绑定降级为数组创建（`BoundArrayCreationExpression`，三后端零发射改动）；元素类型从首个元素推导（空集合默认 `i32[]`）；`..` 字面量数组 spread 展平。
- **限制**：变量 spread（`[..a]`）暂报清晰诊断「spread 目前仅支持编译期字面量数组」（运行期数组合并留后续）。
- 测试 `CollectionExpressionThreeBackendTests` 6 例（Evaluator / IL(net9.0) / Native x86+x64 端到端 + 绑定树形态断言 + 变量 spread 负例）。回归 414 通过。
- **D1 复核销账**：重载转换计分（`ResolveOverloadByScore` 隐式转换罚分 + better-conversion-target 竞拍）早已实现——语义债务 D1 翻转为已实现。

## 未发布（2026-10-01）

### 语言特性：模式匹配 / 嵌套类 / 空条件访问 / 溢出控制 / 运算符重载（2026-09-29 ~ 10-01）
- **模式匹配补全**：IL 后端 relational / logical / property 三类模式发射（`8578abf`）；声明模式 + `when` 子句（`3b23f8c`）；**括号模式 `x is (1 or 2)`**（C# 9 模式分组，`98a7c4e`）；**值类型声明模式 `o is T v`**（unbox.any 路径 + 装箱类型 TypeRef，`18d489b`）。
- **运算符重载落地**：语法层 operator/implicit/explicit（`fe7f068`）→ 绑定与三后端 op_* 发射（`01fbe50`）→ 转换运算符 op_Implicit/op_Explicit 在转换点生效（`ab56c99`）。
- **嵌套类**（`a30b560`）：解析类体内的 class/struct 声明 + 限定名类型 + 嵌套类型登记。
- **`?.` 空条件访问 IL 发射**（`75ae54c`，此前仅求值器路径通，走 Emit 必失败）。
- **checked/unchecked 收尾**（`c5bc8f5`/`dc24aa0`）：IlOpCode 编码表逐条 CLR 校验 + 补 ovf 编码（根因：`Add_Ovf` 单字节编码），溢出检测真正生效。
- **typeof / sizeof**（`975712b`/`9b10f3e`）：语法与绑定落地 + IL 发射（修复 2 个编码与栈增长 bug）。
- **Attribute 语义消费**（`5a5d7e2`）：`[Obsolete]` 在调用点报诊断。
- **数值字面量**：数字分隔符（C# 7.0）验证可用（`55cdd4e`）；`>>>` 仅词法（明确「仅解析」，`acfce7a`）；`??=` 根因定位后归并为统一底层问题（`269d0ed`，转 Skip 桩未实施）。
- **核实已实现**：索引器与元组（`ef873ec`，补测试纠正文档误判）；成员调用 out var + params 修通（`55865aa`）。
- **审计**：语言特性对照表按实测校正（`94264f8`、`2a64b05`）；运算符覆盖审计记录两个新增缺口（`71e375e`）。
- **已知缺口（转 Skip 桩）**：集合表达式（`557b1f1`）、`??=`、`>>>` 语义、ParseExpression 递归护栏（`52c1e99`，尝试失败回退）。

### 阶段 8 里程碑：B2 == B1 fixpoint 达成（字节级一致，2026-09-30）
- **`d17d8e5`**：B2 与 B1 产物**字节级一致**——阶段 8 核心验收「B1 ≡ B2」达成。
- **ilverify 双轨错配清零**：22 条错配按 A/B/C 三类定位归零（装箱 TypeRef 登记挤占 Char / NameExpression compound text 空返回 / ReceiverVarNameOf 缺分支 / 局部签名类型判错 / string 下标 ldelem.ref 误用 / 类方法名表语料规模错位等，`0da3a1e`…`e9a4fee`）。
- **发射产物对齐修复**：.co 轨 TypeDef 命名空间（Binder/IlDriver/IlMetadataBuilder 三处，`8f0eab2`）、字符串下标改发 `String::get_Chars`（`1df7a8c`）、无初始化器变量声明多余 stloc（`ce4932b`，B2 产物首次 CLR 正常加载）、变量声明初始化器下标错位 + EmitBinaryOp 缺位运算符（`bc36027`）、GlyphOf 位运算符字形（非法方法体 59→8，`aed3f47`）。
- **护栏**：产物结构自校验门禁（`4ab5bf6`）+ ilverify 崩溃假阴性门禁修复（`3c1814b`）+ `Corpus_CompileAndDump` 固化为可复用门禁（`25dd428`）。

## 未发布（2026-09-26）

### 阶段 8：B1→B2 全量语料自举通过（2026-09-26）
- **`74ba7ce`**：全量语料（543K，含 CodeGen）自举通过——三元表达式自支撑修复。
- **B1→B2 修复链**：BCL/US 收集数组 2048 定容溢出→扩容（`2beb0fa`/`2875373`）、string[] 参数 Main/局部签名 + Console.WriteLine 签名（`3561836`）、#US 空字符串长度（`708ba5d`）、字符串实例成员索引（`0a86570`）、i32[] 字段初始化 + Stelem_I4=0x9E 澄清（`5c49930`）。

## 未发布（2026-09-25）

### 阶段 8：B1 自举闭环达成（2026-09-25）
- **`9bf1fbc`**：自举编译器（B0 产出）全量自编译 241K 语料通过——B1 自举闭环。
- **B1 探针体系**：依赖子集快速回路（单文件 Binder.co 25s/轮、14 秒自举回路）、探针分层（Binder/Syntax/Symbols，`ScaffoldChainProbe` 系列）。
- **关键修复**：自举解释器 && 不短路的**根本缺陷**（全部 `X != null && !X.IsToken()` 守卫改三元 `?:` 短路，`5480f97`）、类字段作用域（方法体直接引用 `_field`）、块作用域（嵌套局部重复声明）、KnownType 类名前向解析（`438da0f`）、arity 计参（实例方法 param0=this 裸调用省略接收者，`b6d6e55`）、静态类方法 emit（`0d175a3`）、MethodIndex 纯化 + ExprTypeOf 字段/链式推断（`b0808e7`/`a5ca973`）、B0 驱动完整发射自举编译器源码为可加载可运行 .dll（`8f18d79`）。

## 未发布（2026-09-22）

### 阶段 8 前置·类里程碑 C-1 ~ C-4（2026-09-21 ~ 09-22）
- **C-1 ✅（09-21）**：自举 parser this/new 后缀链 + binder 类地基（实例字段/方法收集、顶层/类方法索引对齐）。
- **C-2 ✅（09-22）**：自举 emit 类实例——this→ldarg0、new→newobj、ldfld/stfld、callvirt、TypeDef 字段表 + HAS_THIS 签名、隐式 ctor（`f7e894e`）。
- **C-3 ✅（09-22）**：自举 emit 数组——newarr/ldelem/stelem/ldlen（含字符串数组）+ szarray 签名（`e6d6d26`）；字符串实例成员（s.substring/IndexOf callvirt，`d812a57`）；字段写 stfld + void 实例方法 + 方法尾隐式 ret（`36a29eb`）；string(n) 转换（box Int32 + Convert.ToString，`66ca626`）；IL 汇编器完整吸收（两遍编码 + token 占位，`42fd595`）。
- **C-4 ✅（09-22）**：命名空间下钻（递归 WalkMember，`bb58fa9`）；**自举 Cli compile 子命令**（.co → 物理 .dll 全链落盘，`117de32`）。

## 未发布（2026-09-21）

### 增量五 M5-a0…a5 收官：自举 Emit 全链（2026-09-15 ~ 09-21）
- **M5-a0** 绑定树结构化输出（B0 `--bound-json`，`4c30a19`）；**M5-a1** 自举 Interpreter 后端（树遍历求值 + EvaluatorRuntime）；**M5-a2** B0 端到端（Backend 项目级声明）；**M5-a3** IL 发射骨架（IlEmitter/IlAssembler/IlMetadataBuilder 自举版）。
- **M5-a4 Native 骨架**：自举 NativeEmitter（绑定树 → LIR 文本，与 C# LirPrinter 逐行一致）+ X64Assembler 编码内核切片 1/2/3（REX/ModRM/SIB、LirToAssembler 布局无关符号化差分、runtime stub 一致性）。
- **M5-a5 自举 ManagedPEWriter（2026-09-20 ~ 09-21）**：自举侧实现物理 .dll 写出全链——批 1-3 端到端（纯算术 Main + 局部变量实跑，`7cdbcaf`）→ 多函数（参数/内部调用/控制流，`00dea99`）→ **BCL/字符串**（Console.WriteLine + 字符串字面量，`cfd5702`）→ **字符串运算**（`==`/`!=`/`+`，String.op_Equality/op_Inequality/Concat，`a50ecea`）。

### tools 构建脚本（2026-09-15）
- **tools 新增**：`build-co` / `build-cs` / `build-ui` / `build-ide` 构建脚本；`build-sdk` 同步收集到 `tools\cocoa-sdk`（`System.Core.coa` 落仓，`d6f5b5c`）。

## 未发布（2026-09-15）

### 结构整理（2026-09）：CoaFormat 拆分 + 前端重命名
- **`Cocoa.Compiler` 更名 `Cocoa.CodeAnalysis`**（文件夹 + csproj + 程序集名三位一体对齐命名空间）：更新 7 处 ProjectReference、`Cocoa.slnx`、README/快速上手路径；测试引用的自举目录 `src/Cocoa.Co/Cocoa.Compiler` 不受影响。
- **CoaSerializer 拆分**：门面 `CoaSerializer` + 子命名空间 `Cocoa.CodeAnalysis.Serialization.CoaFormat`（`CoaFormatWriter`/`CoaFormatReader`/`CoaRegistry`/`CoaTypeResolver`/`CoaTextWriter`/`CoaTextReader`/`CoaReadContext`/`CoaText`/`CoaTypeText`），去 partial、实例化协调器。
- **Syntax 目录归位**：`CocoaGreenNodeFactory` 拆 partial 并移入 `Syntax/Green/`，`RedNode` 移回 `Syntax/` 根。
- **cl 目录合并**：`Evaluation/` 单文件目录并入 `Compilation/`（命名空间保持 `.Evaluation`，避免与 `Compilation` 类同名冲突）。
- **nullable 清零**：`Cli/Cocoa.Cli.csproj` 移除 8 个压制编号（0 警告），更新 `Directory.Build.props` 棘轮注释。
- **自举 hex 去重**：5 个 `.co` 的 `HexByte/HexU16/HexU32` 收敛到 `CodeGen/HexCodec.co`。
- 全量回归：C# **53,364 通过 / 0 失败**；自举 native **135 通过 / 0 失败**。

### 阶段 7 增量五 M5-a0…a4 规划：自举 Emit 实施计划（2026-09-15）
- **增量五计划定稿**：5 个子步（M5-a0 结构化输出 → M5-a1 Interpreter 后端 → M5-a2 B0 端到端 → M5-a3 IL 骨架 → M5-a4 Native 骨架）。
- 架构决策：`CodeGen/CodeGen.coproj` 收敛 C# 7 个 CodeGen csproj 为 1，Native/IL 子目录对称；Interpreter 为首个实现目标（树遍历求值，差分验证）。
- 计划文档：`docs-dev/plan/自举实施计划.md` §9。

### 阶段 7 增量四续：break/continue/step + 嵌套控制流（2026-09-15）
- **自举 Binder 新增**：循环栈（`PushLoopLabels`/`PopLoopLabels`）+ `BreakStatement`/`ContinueStatement` → `GotoStatement` 转换；`BuildBound` 补全 break/continue 节点透传（修复被静默丢弃的 bug）。
- **ForRange step 修复**：`hasStep` 条件修正（BuildBound 后 child index 识别）；`LowerBlockStmts` 递归展平嵌套 BlockStatement。
- **BoundCorpus 5→13 条**：新增 while+break（if 内）、while+continue（if 内）、for-range+step、嵌套 for+while；全量 53,364 通过 / 0 失败。

## 未发布（2026-09-14）

### 阶段 7 增量四 M9-a5：自举绑定树差分——控制流降级（2026-09-14）
- 自举 Binder 新增 lowering：`IfStatement` → `ConditionalGoto`+`Label`（无else/有else），`WhileStatement` → `Goto`+`Label`+`Body`+`ConditionalGoto`（双计数器对齐 C# Binder break/continue + Lowerer body 标签命名）。
- C# 基准 `DumpBound` 扩展 `LabelStatement`/`GotoStatement`/`ConditionalGotoStatement`；`SequencePointStatement` 透传。
- `BoundCorpus` 5 组（直线代码 + if + while）逐字节一致；全量 53,364 通过 / 1 跳过。
- 修复：`MakeLeaf` → `Node.MakeToken`；BlockStatement 嵌套扁平化；`_labelCount` 按函数重置 + `_loopLabelCount` 跨函数共享。

### 阶段 7 增量三 M9-a4 收官：诊断消息逐字节对齐（2026-09-14）
- **C# 基准对齐**：语句验证（仅赋值/调用可作表达式语句）；`cannot-declare` 两次重复输出（绑定器两遍各报一次）；`Function 'X' doesn't exist.`/`Variable 'X' doesn't exist.`/`'x' is already declared.`/`Only assignment and call expressions can be used as a statement.` 等消息句式逐字节对齐。
- **差分**：9 组无效程序 C# 诊断输出 `SequenceEqual`；`SelfBinder_Diagnostics_Match_CSharp_ForInvalidCorpus` 测试全绿；全量 53,364 通过 / 1 跳过。

### 阶段 7 增量三 M9-a3：自举 Binder 局部符号差分（2026-09-14）
- **自举侧**：新增 `Binding/LocalSymbol.co`；`FunctionSymbol` 增局部数组与 `AddLocal/LocalCount/Local/LocalTypeOf/ParamType/ReturnType` 访问器；Binder 函数体声明序收集局部，类型解析=显式子句优先、否则值推断（字面量/一元/二元/名称/调用/括号）。
- **C# 基准**：`SymbolDump` 经 `GetProgram()` 绑定树递归收集 `BoundVariableDeclaration`；局部行缩进 2 空格紧跟函数行，仅绑定无错时输出（双方言门控一致）。
- **差分**：语料 11→15（简单局部/嵌套块/多类型推断+显式标注/跨函数与全局引用）逐字节一致；全量 53,362 通过 / 1 跳过。

### 阶段 7 结构重组定稿：程序集级拆分 + cosln 入口（2026-09-14）
- **定稿**：位置保留 `src/Cocoa.Co`（顶层归位复议回退）；coproj 粒度对齐 C# 程序集边界（`Cocoa.Compiler.coproj` 管线库产 `.coa` + `Cli/Cocoa.Cli.coproj` B0 入口），`Cocoa.Co.cosln` 唯一构建入口；蓝图见 `src/Cocoa.Co/README.md`。
- **Backend 项目级声明**：coproj 新增 `<Backend>` property（命令行 `-b` > 项目声明 > dotnet 缺省）；`Cli` 声明 native（自举终态自足）。
- **目录精简**：自举侧通用 `Node` 使终态 ≈30 文件，Compiler 内收敛为 `Syntax/Symbols/Binding`（+增量四 `Lowering`、根级散文件）；`Evaluation` 砍、`Bound` 并入 Binding、7 个 CodeGen csproj 收敛为 1 coproj。

### 阶段 7 增量三 M9-a2：自举 Binder 诊断面 + 函数体检查差分（2026-09-14）
- **诊断面**：自举 Binder 新增 `ReportError`/`DiagnosticCount()`/`DiagnosticAt(i)`（`error: ` 前缀，消息句式对齐 C# `GetDiagnostics`）；7 类检查——未定义变量/函数、调用 arity、未知类型（签名/局部/全局）、重复声明（参数/全局/函数/局部）、main 与全局语句互斥。
- **两遍式绑定**：第一遍声明全部顶层符号（前向可见，对齐 C# 全局作用域语义），第二遍函数体/初始化/类型检查；`MemberCall` receiver、Lambda、Foreach 宽松放行待 M9-a3 类型面收紧。
- **差分演进**：`SelfBinder_ReportsErrors_ForInvalidCorpus` 9 组无效程序双方言同报错；有效语料 11 个符号 dump 逐字节一致且诊断"有/无"双方言一致；`BinderDifferentialTests` 输出剥离诊断行。
- **B0 冒烟**：自足临时源断言符号行 + parser/binder 零诊断；样例 main.co（调用外部定义函数）确认双方言同报未定义。

### 阶段 7 增量三 M9-a0/a1：自举 Binder 符号声明面 + 差分基建（2026-09-14）
- **差分基建**：自举 `Binder/Binder.co`（namespace `MiniBinder`）按 kind+子索引遍历自举 Parser 树（`Node` 补访问器）；`BinderDifferentialTests.SymbolDump(Compilation)` 为 C# 基准，自举 `DescribeSymbols()` 输出同构行（`CanonicalType` 规范名映射 + 字面量 var 推断 + `main: Main` 判定）。
- **符号面差分 11 语料逐字节一致**（函数签名/全局变量/推断/规范名映射）；`SelfBinderDump` 走 Lexer/Parser/Binder 三源 + Evaluator 端到端（复用增量二模式）。
- **B0 扩展**：`Main.co` 输出 `--- symbols ---` 段；`BootstrapperSmokeTests` ×双后端断言 `function Main(): void`/`main: Main`。
- **结构规范统一**：自举源码一类一文件（`Token.co`/`Node.co`/`FunctionSymbol.co`/`VariableSymbol.co` 独立成文件，文件名==主类名），coproj 与 5 处测试源码加载点同步。

### 阶段 7 增量二 M8-a11/a12 收官：自举 Syntax/Parser 完成（2026-09-14）
- **M8-a11 B0 扩展**：`Cocoa.Co.coproj` 纳入 `Parser\Parser.co`，`Main.co` 读文件 → token 输出 → `--- tree ---` 规范树 dump + 诊断行；`BootstrapperSmokeTests` ×双后端（dotnet net9.0 / native x64）断言树与零诊断。
- **M8-a12 错误恢复与诊断差分**：自举 Parser 新增诊断面（`Match` 失配/兜底 token 报告，含行列与期望/实际 kind）；`SelfParser_ReportsErrors_ForInvalidCorpus` 6 组无效程序（缺括号/缺表达式/缺名字/枚举缺逗号/括号未闭合等）**双方言同报错**；有效程序零诊断由 39 语料 + 33 样例的逐字节树比较隐式锁定。
- **增量二验收达成**：样例 33/33、差分语料 39 逐字节一致、无效程序同报错、B0 双后端打印树。下一里程碑：增量三（自举 Binder）。

### 阶段 7 增量二 M8-a9/a10：自举 Parser 样例覆盖率 33/33 全绿（2026-09-14）
- **M8-a9 声明面 + 链式后缀**：类型声明前置修饰符（`public class/struct/interface/enum`）、`enum`（逗号分隔成员 + `= 值`）、`namespace`（块式，名 token 含点号）、类内 `import <dll> { ... }` 块；标识符后缀链改左结合循环（`a.b.c` / `x.y.z.W()` / `a[i].b`）；`IsModifier` 对齐 C# 全集。样例覆盖率 21→26/33（差分语料 36）。
- **M8-a10 数值/lambda/cast**：自举 Lexer 数字 kind 细分 `Number`/`Double`（f 后缀·小数点·指数 → Double，对齐 C# `DoubleToken`）；Parser 补 `DoubleToken` 字面量、**块体 lambda**（`() => { … }`）、cast 操作数降为 unary 级（对齐 `ParseBinaryExpression(6)`）、`IsCastStart` 前瞻补齐。样例覆盖率 26→**33/33 全绿**（差分语料 39，全部逐字节一致）。
- 修复即捕获三处真实缺陷：自举 Lexer float 与 int 同 kind、块体 lambda 的 `{` 被兜底单 token 吞掉、cast 贪婪吞掉低优先级右操作数。

### 项目结构优化：清除 C# 语言残留 + 摊平方言层（2026-09-14）
- **删除 C# 方言死代码**：`SyntaxKindLanguageOwnership`（零引用）、`Cli/Cocoa.Compiler.Cocoa`（`coc` 独立 exe，与 `cocoa` CLI 重复）及其 `Cocoa.Cli.Program.CompileForLanguage`；`Cocoa.Tests/LanguageSeeding.cs`（无注册表的空种子）。
- **摊平方言层**：`Cocoa.Compiler/Cocoa/{Binder,Syntax,Compilation}` 并入核心目录，命名空间 `Cocoa.CodeAnalysis.Cocoa.*` → `Cocoa.CodeAnalysis.*`（去 C# 方言后单语言，无第二实现）。
- **塌缩单语言抽象**：`CocoaSyntaxNode` 并入 `SyntaxNode`；`CocoaCompilation`/`CocoaSemanticModel` 并入 `Compilation`/`SemanticModel`（具体类）；移除 `IParser`/`ILexer`。
- **彻底移除 `Language` 门面**：内建类型解析移至 `BuiltinTypes.Lookup`；节点位置/根成员辅助归位 `SyntaxNode.GetUnreachableCodeLocation/GetDeclarationNameLocation/HasDeclaredFacadeModifier` 与 `SyntaxTree.GetRootMembers/GetDeclaredNamespaceNames`；泛型用法扫描归 `Monomorphizer.CollectGenericUsages`。删除 `SyntaxTree.Language`/`Parse(…, Language)`/`FromGreen(language)`、`Compilation.Language`、`BindProgram(dialect)` 等语言选择面（IDE/测试同步）；顺带移除仅由语言工厂使用的死接口 `IBinder`。
- **文档**：重写 [`CODING.md`](CODING.md) 为现行单语言结构与流程；[`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) v3.0 删除早期双前端重构方案明细；IDE 去 `.cs` 残留（文件提示、`IconCSharpBrush`）。

### 阶段 7 自举：自举 Lexer 完成 + 自举 Parser 进行中（2026-09-13/14）
- **增量一（自举 Lexer）✅**：`src/Cocoa.Co/Lexer/Lexer.co` 结构化 Token（kind/text/行/列/offset）+ `Describe()`；token 面补齐字符串家族（verbatim/raw/插值）、二进制·下划线·后缀数字、`///` 与块注释、运算符/关键字全集；与 C# `CocoaLexer` **非 trivia 逐 token 差分一致（44 语料）**；native ≥1MB 秒级护栏；B0 骨架 `src/Cocoa.Co/{Cocoa.Co.coproj,Main.co}` 双后端（dotnet net9.0 / native x64）可运行冒烟。
- **增量二（自举 Parser）🔄 进行中**：`src/Cocoa.Co/Parser/Parser.co` 递归下降 → 自举 `Node` 树，`Dump()` 与 C# 规范树 dump（`ParserDifferentialTests.TreeDump`）逐字节一致。M8-a0…a8 覆盖：函数/类/结构/接口/构造/属性/字段（含初始化器）、控制流（if/while/do/for/for-range/foreach/try）、`using`/`new`（对象·泛型·数组创建）、数组类型/元素访问/元素访问链、强制转换、`is`/`as`/`??`。**差分语料 39 个逐字节一致；samples 覆盖率 21/33**（扫描工具落盘 `%TEMP%\cocoa-parser-sample-sweep.txt`）。剩余缺口：`namespace`、`enum`（单行/`= 值`）、`import` 块、类型声明前置修饰符、多级链式访问、`switch`/`throw`、插值洞、`>>` 泛型收尾。
- **架构重构（2026-09-14）**：`Cocoa.Compiler.Core` 上移一层并更名 **`Cocoa.Compiler`**（`src/Cocoa.Cs/Cocoa.Compiler`），同步 9 处 csproj 引用与 slnx；全量测试 **53358** 通过。

### 去 C# 方言（只留 .co）——架构塌缩（2026-09-13）
- **C# 方言整体移除**：删除 `Cocoa.Dialects.CSharp`（104 源文件 ~920KB，整前端手写双份 + 逐字节镜像 CSharpBinder）+ `Cocoa.Compiler.CSharp`（csc）+ 6 个方言测试类；迁移/删除全部 `ParseCs` 测试（基线 53494 → 53354，删 ~140 个）。
- **编译器 Core 钩子简化**：删 `Language.CSharp`/`ParseCs`/`.cs` 扩展名分派/`ParametersAreTypeFirst`；语言中间层塌缩——`CocoaLanguage` 并入 `Language` 具体类（删注册表/`GetOrThrow`/抽象分派，单实现直接用）；`Cocoa.Dialects.Cocoa`（108 文件）并入 `Cocoa.Compiler.Core` 单装配件（去反射装载）。
- **B 层重复合并**：`CocoaSyntaxKind`/`CocoaSyntaxKindMappings`/`CocoaKind()` → 共享 `SyntaxKind`；`CocoaSyntaxFacts` → 共享 `SyntaxFacts`（去 `new abstract Kind` 遮蔽与重复 Keyword 表）。
- **IDE/CLI/样例去语言选择**：`cocoa new csharp` 模板、IDE `csharp`/`library-cs` 模板、`.cs` 高亮/图标/文件选择器、`CocoaProjectLanguage.CSharp`、`CSharpDialect` 样例全部移除；文档（语法对照表删除、语法手册 §46、编译手册、快速上手）收敛为单 `.co` 拼写。
- 验证：全量 **53354** 通过 / 1 跳过；IDE/CLI/样例双后端构建绿。

### 6e-M25 阶段 5：声明式语法糖 + 一控件一文件（2026-09-13）
- **声明式层**：`UIView.Body(gui)` 组件约定 + `Ui.VStack/HStack/Group/Panel/Render` 组合子（lambda `() => { ... }`，Elm/Flutter 风格，保序立即模式）；`ImGui.BeginHorizontal/EndHorizontal` + `ImGuiWindow.Horizontal` 水平布局。
- **一控件一文件**：`ImGui` 改 `partial class`，核心留 `ImGui.co`，控件移至 `Widgets/`（Label/CheckBox/TextBox/TrackBar/ProgressBar/Separator/GroupBox/TreeView/Button/Layout）；`System.UI.coproj` 的 `Widgets/*.co` 生效。
- **编译器前提修复**：① `.coa` 零参函数类型 `fnty{;void}` 读侧空段跳过；② `.coa` 方法新增 `virt/abs/ovr/seal` 位（跨库派生 override）；③ 闭包环境类同名捕获字段去重 + lambda 体补 `Lowerer.Lower`（IL/native 遇结构化 `if` 抛错）。按漂移护栏同步 C# 侧 binder。
- **示例**：新增 `samples/Samples/UI/DeclarativeUI`（UIView 子类 + VStack/HStack/Group/Panel）。
- 验证：System.UI（IL）/BasicUI/AdvancedUI/DeclarativeUI（IL）/NativeUI（native）构建并运行；`UiCoreTests` 7 例 + 漂移护栏绿；全量见下。
- 规划 §8 状态行 + §17 实施记录；手册升为阶段 5（新增声明式与代码组织两节）。

### 6e-M25 阶段 4：native 后端 UI + WinForms 控件命名（2026-09-13）
- **native extern 参数编组**（编译器）：`EmitExternCall` 先求值并编组全部实参再统一 `SetArg`（修复运行时调用覆盖已就位参数）；`string → null 结尾 LPCWSTR`（运行时 `ExternWidePtr0..3` + 4 独立编组缓冲）；值类型数组 → 元素区指针（`base+8`）。e2e：`GetModuleHandleW`/`CreateWindowExW`（12 参）原生通过。
- **同一份 System.UI 双后端**：无需 `Win32NativeImports`/简化控件集，`.coa` 直接经 `-b native --platform x64` 构建运行。
- **WinForms 命名**：`Text→Label`、`TextColored→LabelColored`、`InputText→TextBox`、`Checkbox→CheckBox`、`SliderInt→TrackBar`、`SliderFloat→TrackBarFloat`、`CollapsingHeader→GroupBox`、`TreeNode/TreePop→TreeView/EndTreeView`、`BeginChild/EndChild→BeginPanel/EndPanel`；文档增 WinForms 对照表。
- **示例**：新增 `samples/Samples/UI/NativeUI`（native x64 最小集）；BasicUI/AdvancedUI 同步改名。
- 验证：BasicUI/NativeUI 原生构建并进入窗口渲染循环；`UiCoreTests` 5 例绿；全量 **53486** 通过 / 1 跳过。
- 规划 §8 状态行 + §16 实施记录；手册升为阶段 4。

### 6e-M25 阶段 3：主题系统（Dark/Light/Classic + 样式栈）（2026-09-13）
- **预设**：`ImGuiStyle.MakeClassic()`（Dear ImGui Classic 风：黑底灰阶控件），与既有 `MakeDark`/`MakeLight` 三态可运行期切换。
- **样式栈**：`ImGui.PushStyleColor/PopStyleColor`（颜色 LIFO 覆盖，`ColorOf` 栈顶优先）与 `PushStyleVar/PopStyleVar`（新 `ImGuiStyleVar` 枚举：`Alpha`/`FramePaddingX/Y`/`ItemSpacingX/Y`/`FrameRounding`，`VarOf` 生效）；控件全部改经 `ColorOf`/`VarOf` 读取，即时响应覆盖。
- **示例**：`AdvancedUI` 主题按钮三态循环 Dark→Light→Classic；计数为正时 `PushStyleColor` 高亮。
- 测试 +1（`ImGui_PushStyle_Evaluator`：覆盖/回落 + Classic 校验）；全量 **53484** 通过 / 1 跳过。
- 文档：`docs/UI库手册.md` 升为阶段 3；规划 §8 状态行 + §15 实施记录。

### 6e-M25 阶段 2：System.UI 完整控件集 + 键盘/滚轮输入 + Child 滚动（2026-09-13）
- **控件**：`ImGui` 增 `Indent/Unindent`、`Spacing`、`Dummy`、`TextColored`、`SliderInt`、`CollapsingHeader`、`TreeNode/TreePop`，抽出 `Clicked/Fraction/DrawTrack` 复用。
- **文本输入**：`ImGuiIO` 字符队列（`AddInputCharacter/CharAt/CharCount/ClearChars`）+ `ImGui.InputText`（点击聚焦/退格/`maxLen`/聚焦高亮，内部扁平 `char[]` 经 `StringSyscall.StringFromChars`）；`Win32Window.Pump` 接 `WM_CHAR`（`TranslateMessage`，`MSG` 缓冲扩至 48 字节）。
- **子区域与滚动**：`ImGuiDrawList.SetClipRect/ClearClip`（轴对齐裁剪，矩形精确/文本按行剔除）；`ImGui.BeginChild/EndChild`（独立游标/裁剪 + 滚轮滚动，滚动量经 storage 持久）；`Win32Window.Pump` 接 `WM_MOUSEWHEEL` → `io.MouseWheel`。
- **示例**：新增 `samples/Samples/UI/AdvancedUI`（双 `BeginChild` 面板 + 导航树/折叠 + 计数/进度/滑块/输入 + 可滚动列表 + 运行期深/浅主题切换）。
- 测试 +3（`ImGui_Widgets_Evaluator` / `ImGui_InputText_Evaluator` / `ImGui_ChildScrollClip_Evaluator`）；全量 **53483** 通过 / 1 跳过。
- 文档：`docs/UI库手册.md` 升为阶段 2（组件/限制/综合示例）；规划 §8 状态行、§14 实施记录。

### 6e-M25 阶段 1：System.UI（立即模式 UI 库 + Win32 GDI 轮询后端 + BasicUI，2026-09-13）
- **新库**：`src/Cocoa.UI/`（`System.UI.coa`，方案 B 独立库，不进 libs/）。核心：`ImTypes`(ImVec2/ImVec4 struct)、`ImGuiID`(FNV-1a)、`ImGuiStorage`(开放寻址 i32→i32/bool/f32)、`ImGuiStyle`(ABGR 打包 + Dark/Light)、`ImGuiIO`、`ImGuiWindow`+`ImGuiLayout`、`ImGuiDrawList`(顶点/索引/文本命令)、`ImGui` 门面（Begin/End/Text/Button/Checkbox/SliderFloat/ProgressBar/Separator/SameLine）。
- **Win32 后端**：`Backends/Win32Imports`（user32/kernel32/gdi32 import，句柄 nint）+ `Win32Window`（内建 STATIC 类建窗 + PeekMessage/GetCursorPos/GetAsyncKeyState 轮询 + ESC 退出）+ `Win32GDIBackend`（memDC 双缓冲 + DrawList→Polygon/TextOutW + BitBlt）。
- **示例**：`samples/Samples/UI/BasicUI`（显式 Reference System.UI.coa）；端到端弹出窗口并渲染，无异常。
- **编译器修复（支撑跨库 + UI 库）**：① `.coa` 门禁放行跨库 cod 基类 + IL 跨库 `.ctor` 链 + 派生类不重列基类接口（跨程序集 TypeLoad 修复）；② `.coa` 值编解码补 u32/f32；③ 求值器值类型数组默认零值；④ `.coa` 读侧字段/属性类型延后解析（**前向引用**）；⑤ 体读侧 `memberassign` 支持变量目标；⑥ **IL 支持 `f32[]`**。
- 回归：编译器全量 **53480** 通过 / 1 跳过（1 例已知 flaky 重跑通过）；IDE 构建不受影响。
- 规划状态回填 [`docs-dev/plan/UI库规划.md`](docs-dev/plan/UI库规划.md) §13（实施偏离纪要）。

### Cocoa.IDE M6：主题切换 / 语义着色 / 选项页 / 启动弹窗（2026-09-13）
- **编译器侧前置**：`Classifier`/`Classification`/`ClassifiedSpan` 从 `Cocoa.Cli.Repl.Authoring` 物理迁入 `Cocoa.Compiler.Core`（命名空间 `Cocoa.CodeAnalysis.Authoring`），IDE 不再依赖 REPL 程序集；**C3** 构建带位置诊断补 `error:`/`warning:` 前缀，`BuildService` 据此区分严重性并写入错误列表。
- **主题**：`%LOCALAPPDATA%\Cocoa\IDE\settings.json`（`System.Text.Json` + 原子写）+ `App.axaml` `ThemeDictionaries`(Dark/Light) 命名画刷；MainWindow/EditorPane/EditorView/浮窗/Icons/Dialog 共 ~85 处硬编码色资源化。`视图 → 主题` 即时切换并持久化，解决方案树图标随主题重算。
- **编辑器语义着色**：`DiagnosticService` 重解析后随诊断下发 `SyntaxTree`，新增 `SemanticColorizer`（`DocumentColorizingTransformer`：预分类整树 + 按行二分 + 主题调色板），替代 xshd 静态高亮。
- **选项页**：`工具 → 选项`（深/浅主题、编辑器字体/字号、启动显示开关、清除最近列表），保存即时应用。
- **启动「最近/固定项目」窗口**：`StartupDialog` 列出最近 `.cosln/.coproj`（固定置顶、失效置灰、双击打开、右键固定/移除/定位/复制路径）+ 新建/打开入口；`MainWindow.Opened` 按启动参数直开或弹窗。
- IDE 构建冒烟通过；编译器全量 **53477** 通过 / 1 跳过。

### 6e-M24：`///` 文档注释（XML 文档文件 + `.coa` 内嵌 + REPL `#docs`，2026-09-12）
- **语言特性**：`///` 单行文档注释（双方言一致；`////` 及以上归普通注释），新 Trivia `SingleLineDocCommentTrivia`；标签集 `<summary>/<param>/<returns>/<remarks>`，未知标签宽容保留。
- **提取与挂点**：`DocCommentExtractor`（多行合并、结构化标签、格式警告）+ `Symbol.DocumentationText`（Binder 在顶层函数/类/接口/枚举/delegate + 方法/构造/属性/字段/事件共 12 处回填）；格式异常经 `ReportMalformedDocComment` 报警告。
- **XML 文档文件**：`DocIdBuilder`（.NET DocID：`T:/M:/F:/P:/E:`，关键字→`System.Int32` 等全名映射，无参省略括号）+ `DocumentationFileWriter`（保留 `<param name>`、XML 转义、按 DocID 排序去重、无文档跳过）。`build --doc` 与 coproj `<DocumentationFile>` 开启（默认关），exe/library/.coa 三产物均写出同名 `.xml`。
- **`.coa` 内嵌**：manifest 后新增可选 `(docs …)` 段（DocID → 规范化原文）；读侧按 DocID 回填符号 `DocumentationText`（stdlib 等跨程序集符号文档随程序集分发）。
- **REPL**：`#docs`（列出带文档符号）、`#docs <名>`（查看完整文档）、`ls` 符号清单附 summary 首行。
- **stdlib 覆盖**：`System.Core` 的 Console/Math/String/Int32 公开 API 补 `///`（Collections 既有注释一并进入 `.coa`）；`libs/System.Core.coa` 重建入库。
- **修复的阻断缺陷**：多行文档只取首行（换行 trivia 误断块）；类成员文档不入库（枚举漏类成员）；`.coa` 读侧不回填；XML 丢失 `<param name>` 属性。
- 测试 +33（词法/提取/DocID/写出/回填/`.coa` 往返/exe `--doc` e2e/跨程序集 stdlib 文档）；全量 **53471** 通过。
- 设计稿归档 [`docs-dev/archive/文档注释设计.md`](docs-dev/archive/文档注释设计.md)（含实现偏离纪要）。

### 6l/0b：native extern 参数上限移除（7→无限制，2026-09-11）
- 删除前端 `NativeImportValidator` 参数数检查与后端 `MirToLir` >7 抛出守卫——x64/x86 后端本就按 `argCount` 循环处理任意参数量，上限纯为遗留硬编码。
- 新增 e2e：12 参 stdcall `CreateWindowExW`（×x64/x86）+ 5 参 `GetDiskFreeSpaceExW` + 7 参 `ReadFile`。
- 全量 **53438** 绿（0de27ea）。

### 6l/0a：Handle SDK（Handle 基类 + FileHandle/ProcessHandle，2026-09-10/11）
- `System.Core/Handle/` 新增 `Handle`（虚 `Dispose()`，`Raw: long` 句柄）+ `FileHandle`/`ProcessHandle`（override Dispose）+ `Kernel32.CloseHandle` lazy extern；System.Core.coa 重建入库。
- `.coa` 类继承链基类序列化（Handle 前置）；override 解析走全继承链（`classType.GetMethods`）；`OrderClassesByBaseFirst` 改语法级依赖解析（`BaseType` 未就绪时读 `Syntax.BaseTypes`），解决 SDK 构建下 FileHandle 先于 Handle 处理导致的 override 失败。
- HandleThreeBackendTests 4 例 × 三后端绿；全量 **53435** 绿（8fb456b/047127e）。

### 阶段 6 收尾 C9 收官（2026-09-11）
- 并轨期清账六步 A-F **全部落地**：Step B foreach 消费 .coa 集合 + Dictionary 枚举器（26/26）→ Step C 统一动态链接（闭包 NRE 消除）→ Step D fnty/evt/dlgalias 库体序列化（含 delegate 真实类型化 M0-M6）→ Step E refcod 拓扑 + 跨库同名 CS0104 式消歧 → Step F 动态链接运行期闭环（事件/链式/捕获闭包，专项 71/71）。
- 文档同步（阶段6收尾方案状态行 / 开发计划 G7·C9 行）+ 全量回归 **53438** 绿；详见 [`docs-dev/阶段6收尾方案.md`](docs-dev/阶段6收尾方案.md)。

### UI 生态系统规划定稿（Handle + System.UI，6e-M25 规划，纯文档）
- 新增 [`docs-dev/plan/UI库规划.md`](docs-dev/plan/UI库规划.md)：① `Handle` 通用资源句柄类型入 System.Core（`Raw: long`，修复既有 import `i32` 句柄 64 位截断隐患）；② `System.UI` 独立 `.coa` 库（`src/Cocoa.UI/`，ImGui 式立即模式，IL 完整 + Native 简化双后端，GDI 轮询后端）；③ 远期声明式语法糖（函数调用风格）。
- 关键决策（ADR A1-A7，登记 docs-dev/README §4）：立即模式（XAML 式标记不采用）；无回调轮询架构（DefWindowProc 地址 + PeekMessage，规避 WNDPROC 函数指针）；分发方案 B（Reference 显式引入，不进 libs/ 避免自动枚举吞并）；UI 库位于 `src/Cocoa.UI/` 与 Cocoa.Cs/SDK 平级。
- 同期定位两项**编译器前置增强**：`.coa` 序列化门禁扩展（带属性实例类/含 body 静态类入库——Handle/实体类硬前置，与「流式库」前置项同源）；native extern 参数上限 7→12+（CreateWindowExW 12 参硬需求）——两项均已于 6l/0a、6l/0b **实施落地**（见下方条目）。
- 文档：`docs-dev/README.md`（plan/ 表 + ADR 索引 ×5）、`docs-dev/开发计划.md`（新增 §6l 执行序列 0a-6）同步。

### 自举 IO 底层原语收口 + System.IO 门面化前期（P1/P2/P3）
- `ReadAllBytes` / `WriteAllBytes`（二进制全读写）三后端落地：native `_fileBuffer` `_wfopen/fread×2 计长+回零重读 / fwrite`，fail→空数组；`RuntimeIoSyscallThreeBackendTests` 覆盖往返。
- 新增 UTF-8↔UTF-16 原语 `StringFromBytes` / `StringToBytes`（三后端；native 经 MultiByteToWideChar 与手写代理对编码），顺带修复 IL 调用 facade receiver 压栈序缺陷。
- `LaunchProcess` 由 2 参升 3 参（`workdir`），native 用 `SetCurrentDirectoryW` 临时切换 + `_wsystem` + 恢复；既有 LaunchProcessTests 迁移。
- FacadeTargets 扩列 `System.IO.{File,Directory,FileInfo,DirectoryInfo,FileStream,StreamReader,StreamWriter}` 与 `System.Diagnostics.{Process,ProcessStartInfo}`（可口供 IL facade 直连 BCL）；`System.IO.File` 转 `facade class`，System.Core.coa 重编入库。
- 全量回归 **41879** 绿（1 Skip：native 子进程相对 cwd 落点待核）。
- 已知边界：`.coa` 序列化门禁仍为 6b 后置——带属性实例类 / 含 body 静态类不可入库，`System.IO`/`System.Diagnostics` 库本轮撤回，后续作为「流式库 + Process 完整状态机」前置项（见 docs-dev/plan/自举缺口分析.md）。

### 项目格式重构（INI → SDK-style XML，2026-09-06）
- `.cocproj`/`.cscproj` → 统一 `.coproj`；`.cosln` 与 `.coproj.user` 一并 XML 化（`<Solution Version="1">` / `<Project Version="1">`）；旧 INI 解析器移除。
- SDK-style 结构：5 组 `PropertyGroup Label`（Language / Assembly / Target / Output / Build）+ `ItemGroup`（Source / Reference / Import / Content）+ 组级 `Condition`（最小子集；默认值守卫 `== '` 惯用法）。
- 属性面：必填 `<Language>`（Cocoa / CSharp，单语言项目）、`OutputType`（Executable / Library / Cocoa）、`StartupObject`（三种形态）、`TargetFramework`、`Configuration`（Debug/Release，`--debug/--release`）取代旧 `output`/`entry`/`dotnetRuntime`/`debug`；新增程序集元数据 / `TargetOS` / `Subsystem` / `ApplicationIcon` / `Content`；移除 `incremental`；`Platform` 默认 `AnyCPU`（native 显式指定）。
- CLI 扩展名统一 `.coproj`；`cocoa new` 五模板 XML 化；`add/remove reference` 改 XML DOM 增删。
- 迁移：18 个 samples + `samples.cosln` + `src/Cocoa.SDK/*`（含错拼文件名转正）。
- 测试：解析器重写（XML/守卫/Condition/`.user`/未知元素）+ Compiler e2e 迁移；全量 **41866** 通过。
- 文档：`docs/项目格式规范.md` 更新；`docs/编译手册/快速上手/语法手册(§46.1)/互操作手册/ARCHITECTURE` 同步；更新记录入 `docs-dev/开发计划.md`。

### 文档体系整理（本轮）
- 文档分层重构：`docs/`（正式参考）与 `docs-dev/`（开发文档：总纲 / `plan/` 规划 / `archive/` 已实现归档）分离；新增双 README 索引 + [docs/文档格式规范.md](docs/文档格式规范.md)（全仓 .md 约定）。
- 合并三族重叠文档：架构（实现目标 + Roslyn 蓝图 + 符号模型对齐 → ARCHITECTURE §9/§10）、IR（前端拆分 + HIR/LIR 格式 → plan/IR分层与格式设计）、标准库（类库设计 + SDK 增强 → 标准库设计）；消除全部纯进度流水文档（S5/S7/项目结构重组/委托方案，决策已吸收）。
- 修复 33 处文档坏链；新增 [docs/快速上手.md](docs/快速上手.md)；语法手册状态标记核对补齐。

### `.coproj` 零功能元素接线 + console 模板实例化（2026-09-06）
- `<Content CopyToOutput>`：按 glob 复制到输出目录（保留相对路径 / 越界回退文件名），增量命中与全量两路径均幂等执行，未命中告警。
- `<Subsystem>`：native PE 头子系统（`Console` 默认 / `Windows` 无控制台窗口），经 EmitNative 全链透传。
- `<TreatWarningsAsErrors>`：源码 / Content 模式未命中、`[imports]` 未实现、诊断 Warning 级统一升级为错误，构建失败。
- `cocoa new console` `main.co` 升级为有代表性示例（阶乘函数 + 数组 + 循环 + 字符串拼插）；dotnet / native x64 双端冒烟通过。
- 新增 `ContentCopyTests` 4 例、`SubsystemPEEmitTests` 2 例、`TreatWarningsAsErrorsTests` 3 例；文档（项目格式规范 / 编译手册）同步。

## 2026-09-05 ~ 09-06

### ⭐ delegate 真实类型化（6e-M22，M0-M6 七提交全落地）
- delegate 由语法糖升级为**存续运行期真实类型**：IL 真 `MulticastDelegate` 子类 / Evaluator 调用列表对象 / native 委托对象（`[vtable][list]`）。
- 多播 `+` / `-` / `==`：`Delegate.Combine/Remove/Equals` 调用列表语义；快照遍历调用；`null` 引用相等。
- 事件迁移 C# 式 add/remove（后备字段 = 委托类 Combine/Remove + Invoke 触发）；泛型 delegate + `<in T>`/`<out T>` 型变（安全位诊断、参数逆变 + 返回协变）。
- 委托/事件/泛型全后端 e2e 用例 +25；全量 **41871** 绿；`System.Core.coa`/`System.Collections.coa` 重建。

## 2026-08-24 ~ 09-05（阶段 6 收尾延续，择要）

- 8-30：双前端全量拆分 + 双层 IR 落地（Roslyn Y 决议：Cocoa/CSharp 独立节点层 + 共享规范 IR 作 .coa 模块层）。
- 8-26：6e-M23 out/ref 参数完整版（修饰符 + 明确赋值分析 + `Int32.TryParse(s, out v)`）；G7-core 泛型 `.coa` 序列化消费闭环。
- 8-24：6e-M19 对象模型（System.Object 基类 / 全类型成员方法 / System.Type / native vtable + null·is·as）。
- 8-23：6e-M21 数值类型全集（i8..u64 / f32 / f64、字面量后缀、无符号语义、SSE 单精度）。
- 8-22：6e-M17 内部调用与互操作（syscall / import 块 / extern 元数据 / `.coa` v2 容器类序列化）。
- 8-21：6e-M15 双前端拆分（`.co` / `.cs` 按扩展名分派）；6e-M14 标准库（System.Math/String/Array 冒烟 54 断言全绿）。
- 8-18：6d 项目系统（`.coproj` / `.cosln` + 增量缓存 + 单二进制 `cocoa` CLI）。

> 更早阶段 0-5（IR 层 / 运行时 IR 化 / IL 自研 / 输出与项目系统）见 [docs-dev/开发计划.md](docs-dev/开发计划.md)。