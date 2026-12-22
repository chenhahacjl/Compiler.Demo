# 设计文档：Co 编译器 1:1 实现 Cs 的符号级单态化 + bound-body 替换

> 目标：让 Co 自举编译器能 1:1 消费外部 `.coa` 泛型类实例
> （`new ImmutableArray<i32>(xs, 2)`），对齐 Cs 的
> `RegisterCoaGenericDefinitionsForSeed` + Monomorphizer + `BoundTreeSubstituter`。
>
> 状态：**阶段 1、2、3（签名 + body 解析/替换/转换）、4（coa gcls 读取 + 实例化连通）已完成**。
> 剩余：接线（阶段 4 剩余：new Foo\<i32\> → 合成类进 _root + 绑定转换后方法体）、阶段 5（重新生成 B1 + 独立构建脚本）。
> 每阶段须单独验证、用户确认后再进入下一阶段。
> 安全点 HEAD=de740d86（全绿）。执行纪律见 AGENT.md 顶部。

---

## 0. 为什么必须重写骨架（问题定性）

Co 当前的泛型是**文本 AST 模板克隆**：
- `PrepareGenericClasses` 遍历 `_root` 找 `new Foo<i32>` → `SynthesizeGenericClass`
  (`CloneAst` + 字符串替换 T→i32 + `_root.Add`)
- 方法体 emit 直接吃 `Node`（AST）：`GetFunctionBody` 返回 `_boundRoots[i]`（Node 树），
  `IlDriver` → `emitter.EmitFunction(asm, binder.GetFunctionBody(fn), ...)`

问题：真实 `ImmutableArray<T>` 的方法体里有递归 `new ImmutableArray<T>` / 返回
`ImmutableArray<T>`，文本克隆无法区分"开放类型参数 T"与"具体实参 i32"，导致
`ImmutableArrayT__` 错误合成与死循环（前两次尝试均失败并回退）。

Cs 的做法是符号级：实例是 `NamedTypeSymbol`，成员由 `TypeSubstituter` 替换，
方法体是 **bound tree**，由 `BoundTreeSubstituter` 按定义→实例映射改写。这是
抗递归的（缓存先占槽 + 符号身份替换，不靠遍历文本）。要 1:1 必须先有这些底座。

---

## 1. Cs 参考实现清单（1:1 对照表）

| Cs 件 | 职责 | Co 现状 | 是否需要新建 |
|---|---|---|---|
| `TypeSymbol` | 类型对象树（非字符串） | 已存在（Name/ElementType/IsArray） | 复用，按需扩展 |
| `NamedTypeSymbol` | 命名类符号 | 已存在（字段名/类型仍为 string） | 复用，成员类型渐进对象化 |
| `TypeParameterSymbol` | 类型参数符号 | 无 | **新建**（阶段 1） |
| `TypeSubstituter` | 按 map 替换类型 | 只有字符串 `SubstituteType` | **新建**（阶段 1） |
| `GenericTypeInstantiator` | 按(定义,实参)去重缓存实例，先占槽防自引用递归 | 无 | **新建**（阶段 2） |
| `InstantiatedTypeSymbol` | 实例符号，成员惰性物化 | 无 | **新建**（阶段 2） |
| `BoundTreeSubstituter` | bound-body 按定义→实例映射改写（类型/变量/字段/方法） | 无（emit 直接吃 AST Node） | **新建**（阶段 3） |
| `Monomorphizer.Expand` | 收集活实例化 + BFS 闭包 + 方法体重绑 + 发射清单 | `PrepareGenericClasses`（文本克隆） | **重写**（阶段 3/4） |
| `RegisterCoaGenericDefinitionsForSeed` | 把 coa 泛型定义注册成种子 | 无 | **新建**（阶段 4） |
| coa 泛型定义读取（gcls + bodies） | 从 .coa 重建泛型定义符号+开放体 | `Cocoa.Compiler.Format` 最小 reader（仅 fn/glb） | **扩展**（阶段 4） |
| emitter mangled 三表 | ctor/字段/方法表按 mangled 名登记 | 仅当前源码类 | **扩展**（阶段 5） |

---

## 2. 分阶段计划

### 阶段 1 — 类型对象底座：`TypeParameterSymbol` + `TypeSubstituter` ✅ 已完成
**实现**：扩展 `TypeSymbol`（IsTypeParameter/TypeArgs + CreateTypeParameter/CreateGeneric），
新增 `TypeSubstituter.co`（TypeSubstMap + BuildMap + Substitute，named/array/typeParameter）。
**验证**：`TypeSubstStage1Probe` 通过（T→i32、T[]→i32[]、Box<T>→Box<i32>）。
（以下为原目标描述）

**目标**：Co 已有 `TypeSymbol`（Name/ElementType/IsArray）和 `NamedTypeSymbol`，
但**缺类型参数符号与替换器**。补这两个，与字符串类型名并存（渐进，不一次性替换全场）。

- 新建 `Symbols/TypeParameterSymbol.co`：`class TypeParameterSymbol extends TypeSymbol`
  （持 name + 可选约束），`Create(name)`。
- 扩展 `TypeSymbol`：加 `IsTypeParameter` 判定（name 以 `!` 前缀或独立子类标记；
  Cs 用 `!` 前缀标记编译器权威身份，可借鉴）。
- 新建 `Symbols/TypeSubstituter.co`：`BuildMap(tparams: TypeSymbol[], args: TypeSymbol[])` → map，
  `Substitute(type: TypeSymbol, map)` → 新 TypeSymbol（覆盖 named/array/typeParameter）；
  返回新对象不改原对象。
- 保持 `FunctionSymbol._paramTypes/_ReturnType` 与 `NamedTypeSymbol` 字段类型仍为 string
  （阶段 1 只在泛型新路径用对象），提供 `TypeSymbol ↔ string` 桥接（保留 `MakeMangled`）。

**验证**：轻量探针——建 TypeParameterSymbol T + 实参 Int32，BuildMap 后
`Substitute(T)` 得 i32；`ArrayOf(T)` → `i32[]`；named `Box<T>` → `Box<i32>`。
不碰自举全链。
**风险**：低（纯新增类 + 小扩展，不改 emit）。

### 阶段 2 — 实例化器：`GenericTypeInstantiator` + `InstantiatedTypeSymbol` ✅ 已完成
**实现**：新增 `GenericTypeDefinition.co`（模板）、`InstantiatedTypeSymbol.co`（实例，惰性物化）、
`GenericTypeInstantiator.co`（先占槽缓存 + Populate）。
**验证**：`GenericInstantiatorStage2Probe`（30s 硬超时）通过——
`Node<T>{next:Node<T>,value:T}` 自引用**不死循环**，SELF 指向自身半成品槽，去重命中。
（以下为原目标描述）

**目标**：按 (定义, 实参) 去重缓存，**先占槽**再物化成员（对齐 Cs 防自引用递归）。

- 新建 `InstantiatedTypeSymbol.co`：持 GenericDefinition + TypeArguments，
  `EnsureMembersMaterialized`（惰性、幂等）。
- 新建 `GenericTypeInstantiator.co`：以 `mangled 名 → 实例` 的 string-key 缓存（Co 无
  ConditionalWeakTable，用 binder 实例上的 string[] 键表 + 先占槽）。
- `Populate`：字段/方法/属性签名经 `TypeSubstituter` 替换；构造器名改为实例名；
  属性访问器只由属性循环创建（避免 CS 提到的重复 def → InvalidProgram）。

**验证**：轻量探针——`class Node<T>{ next: Node<T> }` 实例化 `Node<i32>`，
确认缓存先占槽不自引用递归、字段 next 类型为 `Nodei32__`。**带 30s 硬超时**。
**风险**：中（递归点，必须先占槽；探针必须带超时）。

### 阶段 3 — bound-body 表示 + 替换器
**已完成部分（签名替换）**：`GenericTypeDefinition`/`InstantiatedTypeSymbol` 增加方法签名
（名+返回+参数，扁平参数区），`GenericTypeInstantiator.Populate` 经 TypeSubstituter 替换签名。
验证：`At(index:i32): T` → `At(i32): i32`（MRET/MP0=i32），自引用仍不死循环。
**剩余部分（方法体）**：让方法体成为可替换的 bound tree（见下原目标）——尚未做，
且发现 Co 已有 3b 雏形：`BindGenericInstances`（Binder.co L220）用 SetSubstTable + CheckFunctionBody
对泛型函数做 AST 重绑。完整 bound-body 替换与 typed 语句天花板重叠，暂缓，待阶段 4 接 coa 时再定。

**目标**：让方法体成为可替换的 bound tree（而非直接 emit AST）。

- 现状：`GetFunctionBody` 返回 AST `Node`。需要把方法体在 binder 阶段绑定成
  bound tree（项目已有 `BoundBlockStatement` 等 79 个 bound 类——阶段 3 让 Binder
  真正产出并保存它们，`_boundRoots` 从 Node 改为 BoundBlockStatement）。
  这一步与"typed 语句"缺口重叠，需特别小心（Cs 求值器分派限制，AGENT.md 已记）。
- 新建 `BoundTreeSubstituter.co`：按定义→实例映射改写 bound body
  （类型替换、变量按序对位、字段/方法符号重定位）。
- `emitter.EmitFunction` 改为消费 bound tree（或保留 AST 路径、bound 路径二选一）。

**验证**：轻量探针——对开放 bound body 替换后发射，运行得正确值。
**风险**：高（动 emit 输入契约 + typed 语句天花板）。**此阶段可能要先解决 typed 语句
在 Cs 求值器的分派问题，或采用"实例方法体仍从 AST 重绑"的折中（见阶段 3b）。**

### 阶段 3b（若 3 受阻）— 实例方法体重绑（AST 重绑替代 bound-body 替换）
Cs 对源码泛型定义用的是"从定义语法重绑 + T→实参映射"（`BuildFunctionBodyForMonomorphization`），
只对 coa 来源用 bound-body 替换。Co 可先做前者：对每个活实例，克隆定义 AST、
注入 T→实参映射后重新绑定方法体（复用现有 `SubstituteTypeParamIn` + 新的 subst 映射），
避免引入完整 bound-body 层。**仅当阶段 3 受阻时启用，需用户确认。**

### 阶段 4 — coa 泛型定义读取 + 种子注册
**已完成部分（gcls 读取）**：新增 `CoaGenericReader.co`（置于 Cocoa.Compiler/Binding，
使自举语料包含它），从真实 .coa 文本读 (gcls ...) → GenericTypeDefinition：
全名、tparams、字段（!Owner.T→类型参数、@prim→基元、[]→数组）。
注意 .co 源码子集限制：用小写 `string.substring`、`Char.IsDigit`、`EvaluatorRuntime.ParseInt`，
不用 Substring/char 范围比较。
验证：`CoaGenericReaderStage4Probe` 读到 ImmutableArray tp=1 fields=2，
_items=!T[] / _count=i32 正确还原（30s 硬超时）。
**剩余部分（种子注册 + 方法体）**：把读出的定义注册进实例化流程 + 方法体来源
（3b AST 重绑 vs 完整 bound-body），在阶段 5 接线时定。

**目标**：从 `.coa` 读 gcls（泛型定义：类型参数/字段/方法签名）+ 开放 bound body，
注册成实例化的定义符号（对齐 `RegisterCoaGenericDefinitionsForSeed`）。

- 扩展 `Cocoa.Compiler.Format/CoaReader.co`：读 gcls 条目（前面 dump 已见 `(gcls ... tparams:1)`
  + `(fld ...)` + `(fn ...)` + `(par ...)`），重建为定义符号 + 开放体。
- 注入点：`BuildDllHex(source)` 需增加"库定义"入参（或全局注册 API），
  由驱动（Cs 侧 probe / Cli）把 `System.Collections.Immutable.coa` 的定义读进来注册。
  这是 1:1 对应 Cs 的 `coaLibraries` 参数。

**验证**：轻量探针——注册 ImmutableArray 定义后 `new ImmutableArray<i32>(xs,2)` +
`x.Length` 能编译并运行（走原生 dotnet 子进程，带超时）。
**风险**：中高（coa 格式读取 + 注入点改动）。

### 阶段 5 — emitter 三表登记 mangled 名
**目标**：`CtorToken` / `FieldToken` / `ClassMethodToken` 能解析 mangled 实例类名。

- `IlDriver` 类 token 表构建时，把活实例化类纳入 classCtorNames/classKeys/fieldKeys/methodKeys。
- mangled 名与 `MakeMangled` 一致（阶段 1 桥接保证）。

**验证**：阶段 4 探针扩展到 `Add()`/`Create()` 等成员调用（全程 mangled 解析）。
**风险**：中。

---

## 3. 验证策略（硬性）

- 每阶段只跑**单个轻量探针**，子进程硬超时 ≤30s + `Kill(entireProcessTree:true)`。
- 阶段门：differential 40/40（几分钟，单进程）后才提交；全量 fixpoint 仅在用户明确允许时跑一次。
- 绝不并行多个测试、绝不无限 `WaitForExit()`（AGENT.md 纪律 1/2）。
- 任一阶段引起死循环/基线回归 → 立即回退到上一个全绿提交。

## 4. 依赖关系

```
阶段1 (TypeSymbol+Substituter)
  └→ 阶段2 (实例化器+先占槽)   ← 递归风险点，超时保护
       └→ 阶段3 (bound-body 替换) [或 3b AST 重绑]
            └→ 阶段4 (coa 定义读取+注册)
                 └→ 阶段5 (emitter mangled 三表) → 目标达成
```

阶段 3 是最大不确定点（与 typed 语句天花板重叠）。建议先做阶段 1→2 验证底座，
再评估 3 vs 3b 的选择。

---

## 5. 开放问题（需用户拍板）

1. 阶段 3 走完整 bound-body 替换（重、与 typed 语句重叠）还是 3b AST 重绑（轻、折中）？
   ——建议先做 1→2，到时再定。
2. coa 定义注入点：`BuildDllHex(source)` 加参数 vs 全局注册 API？
   ——建议加可选参数（对齐 Cs `coaLibraries`），不破坏现有调用。
3. 每阶段提交粒度：小步提交（推荐）vs 整特性提交？
