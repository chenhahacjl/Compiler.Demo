# native 编译器内存失控 —— 排查假设（2026-11-25）

> 背景：`tools\cocoa-co\cocoa.exe`（Cs 前端构建的 native 编译器 + `.coa` 库）在**大输入**下内存爆炸，
> 连续 3 次把工作站拖到死机重启。本文记录实测数据、代码级证据、假设排序、修复方向，以及在**隔离环境**里
> 才允许做的确认实验。**本机禁止复现**（见 `工具链路线与已知限制.md` §3.1）。

---

## 1. 实测数据（看门狗 100ms 采样，1GB 软上限）

| 输入 | 峰值内存 | 耗时 | 说明 |
|---|---|---|---|
| 5 个 .co / 145 KB | 5 MB | 0.3 s | 输入依赖不全，绑定期早退（`ERR:no functions`） |
| 20–86 个 / 0.36–0.42 MB | 37–42 MB | 0.4 s | 同上（`error: Type 'Node' doesn't exist.`） |
| **137 个 / 1.22 MB（有效输入）** | **≥1093 MB（9.4 s）** | 9.4 s | 被 1GB 看门狗杀掉；系统仍 OOM |

对照：**托管** self-host 编译器编译同一 137 文件 → ~4–5 min，`SelfHostSelfTestProbe` 长期稳定通过；
`build-selfhost.ps1` 逐字节复现 bootstrap 也稳定。差异只出现在 **native 运行期**。

---

## 2. 代码级证据（只读，未运行 native）

### 2.1 native 运行时是 bump allocator，**没有 GC、没有 free**

`src\Cocoa.Cs\CodeGen\Cocoa.CodeGen.Native\RuntimeFunctionEmitter.Numerics.cs:307` `EmitAlloc()`：

- 首次分配：`VirtualAlloc(0, 1MB, MEM_RESERVE|COMMIT, RW)`，之后按 `HeapPtr` 线性 bump；
- 当前块放不下时：**再申请一个新块**（大小 = max(size, 1MB)）并**丢弃旧块的剩余空间**；
- **全函数没有任何释放路径**（无 free、无 GC、无 arena reset）。

⇒ 程序生命周期内的**所有**临时对象（字符串拼接中间值、数组扩容副本、装箱值）永久驻留。

### 2.2 编译器的 PE 管线是「十六进制字符串」驱动的

- `IlAssembler.co` / `HexCodec.co`（`HexByte/HexU16/HexU32/HexI32`）把每条指令编码成 hex 字符串；
- `IlMetadataBuilder.co`（`TablesHex/StringsHex/UsHex`）把每个元数据流拼成 hex 字符串；
- `ManagedPeWriter.co`、`IlDriver.co` 再用 `+` 把各段拼接成最终 DLL 的 hex。

一个 ~418 KB 的 DLL = **~836K 个 hex 字符**，通过**逐段字符串拼接**产生。字符串不可变 + 无 GC ⇒
峰值内存 ≈ **累计复制量**，而累计复制量随输出规模近似 **O(n²)**（每次 `+` 复制左侧全部内容）。

⇒ 这解释了「5 文件 5 MB → 137 文件 >1 GB、9 秒级」的非线性曲线：native 侧不是慢，而是**分配后永不回收**。

### 2.2b 已定位并修复（2026-11-25）：逐字节 hex 拼接

根因就是 `IlDriver` 的整映像 hex 化：

```co
// 修复前：每字节一次字符串拼接 → O(映像²) 字符复制
var hex = ""
while b < pe.Length { hex = hex + HexCodec.HexByte(pe[b]); b = b + 1 }
```

托管量化（`AllocProbe`：Cs 前端编出的 self-host 编译器，进程内 `GC.GetTotalAllocatedBytes`）：

| 形状 | 函数数×语句 | DLL | 分配 | 耗时 |
|---|---|---|---|---|
| 修复前 narrow | 2400×1 | 153 KB | **50 333 MB** | 18.9 s |
| 修复后 narrow | 2400×1 | 153 KB | **3 773 MB** | 2.3 s |
| 修复后 wide | 40×60 | 42 KB | 103 MB | 0.12 s |
| 修复后 mid | 200×12 | 53 KB | 117 MB | 0.15 s |

- 修复方式：**按 256 字节分块累积**，最后一次性拼接（hex 内容逐字节不变，differential 6/6 证明）。
- 真实语料收益：`build-selfhost` ~5 min → **6.4 s**；自测 4–5 min → **4 s**；全链门禁 ~35 min → ~2 min。
- 剩余二次项：分配量随**元数据行数**平方增长（narrow vs wide 对照）→ 下一个热点是
  `IlMetadataBuilder.TablesHex/StringsHex/UsHex` 的逐行拼接（同样是「分块化」就能解决）。

### 2.3 次要风险（顺带记录的潜在缺陷）

- `Syntax\Node.co:43 Add()`：`_items` 初始为 `new Node[0]`（`MakeToken`），扩容写成
  `new Node[_items.Length * 2]` → 长度仍为 0，随后 `_items[_count] = child` 越界。
  当前语料没有「对 token 节点 Add」的路径所以未触发，但属真实隐患（应改为 `Math.Max(4, len*2)`）。

---

## 3. 假设排序

| # | 假设 | 置信度 | 备注 |
|---|---|---|---|
| H1 | **无 GC 的 bump allocator + 编译器 hex 字符串管线**（累计分配量 ≈ O(n²)） | 高 | 与实测曲线、代码证据一致 |
| H2 | 某个数组倍增循环在 native 下不收敛（每次翻倍、永不满足退出条件） | 中 | 需要计数器实验区分（见 E1） |
| H3 | native 代码生成在特定构造上语义偏差（如 `.Length`、字段赋值）导致循环失控 | 低–中 | 小样例（接口分派/12 方法调度）均正常 |
| H4 | 1 MB 块内剩余空间被浪费，放大峰值 | 低 | 只能解释常数因子 |

**判别方法**：H1 下「总分配字节数」随输入平方增长且**远大于**产物大小；H2 下会看到同一个长度值反复翻倍
（可用 Alloc 计数器 + 打印每次 grow 的 size 观察）。

---

## 4. 修复方向（按性价比）

### A. 把 PE 管线从「hex 字符串」改成「字节缓冲」（推荐，收益最大）

- 用可增长的 `u8[]`（或 `i32[]` 字缓冲）替代 hex 字符串，`Append` 直接写字节，最后一次性输出。
- 收益：① 分配量从 O(n²) 降到 O(n)；② 托管路线也提速（现在 4–5 min 大部分耗在字符串拼接）；
  ③ 彻底消除 native 无 GC 下的主要内存压力。
- 代价：动 `IlAssembler`/`IlMetadataBuilder`/`ManagedPeWriter`/`IlDriver` 的核心接口（大改，但可分批：
  先换 `IlAssembler` 的指令编码，再换元数据流，最后换外层拼接）。
- 风险控制：每批都用现有 differential + fixpoint 门禁证明**产物字节不变**。

### B. native 运行时的 arena 分代/重置（治标但小）

- 编译器是「逐函数发射」的批处理：可以在**每个编译单元/阶段**结束时重置 arena（需要保证没有跨阶段引用，
  例如 `.coa` 绑定的符号必须常驻 → 分两个 arena：常驻 + 临时）。
- 收益：峰值从「全程累计」降到「阶段峰值」。代价：需要明确生命周期，容易埋 UAF。

### C. 分片编译 + 链接（架构级）

- 把大语料切成 N 片各自编译成模块再链接，每片独立进程 ⇒ 进程退出即回收。
- 代价：需要模块级链接/符号合并，`IlDriver` 目前是单模块直出 PE。

---

## 5. 隔离环境下的确认实验（**不要在本机做**）

前置：Windows VM 或容器，进程放进 **Job Object**（`JOB_OBJECT_LIMIT_PROCESS_MEMORY = 1.5 GB`，
硬上限，超限由内核终止——比用户态看门狗可靠），并保留 100 ms 采样日志。

| 实验 | 做法 | 期望（若 H1 成立） |
|---|---|---|
| **E1** | 给 `EmitAlloc` 加一个 `totalBytes` 累加器 + 退出时打印；跑 5/20/50/137 文件切片 | 总分配 ~O(n²)，137 文件时达 GB 级，产物仅 ~0.4 MB |
| **E2** | 托管路线加 `GC.GetTotalAllocatedBytes(precise:true)` 打印，跑同一输入 | 总分配同为 O(n²)，但**峰值**受 GC 限制在数百 MB |
| **E3** | E1 上加「每次 grow 打印旧/新长度」 | H1：grow 次数正常、总量巨大；H2：同一长度反复翻倍不停 |

E1/E2 的差值就是「无 GC」造成的净增量，可直接量化收益（也验证 A 方案的必要性）。

---

## 6. 结论（当前状态）

- native 路线**在小样例上可用**（`build-co.cmd` 冒烟：类/字段/循环/Console，exit 0）；
- **大输入不可用**，根因是 native 运行时无 GC + 编译器 hex 字符串管线的 O(n²) 分配，而非单点代码 bug；
- 真要打通「native 自举闭环」，正解是 **A（字节缓冲管线）**；B/C 是备选；
- 本机纪律：不得再把多文件 `master.co` 交给 native 编译器（见 `工具链路线与已知限制.md` §3.1）。
