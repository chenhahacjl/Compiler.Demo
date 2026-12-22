# Build the Cocoa SDK (System.Core, System.Collections.Immutable, ...) with the SELF-HOST CLI.
# No C# Cocoa.Cli is built or invoked: the full .co corpus (Cocoa.Compiler + Cli/Main.co) is compiled
# with the frozen bootstrap into a fresh cli.dll, which then builds Cocoa.SDK.cosln (OutputType=Cocoa
# -> .coa with an embedded `(source ...)` payload) and the results are collected into
# src\Cocoa.Cs\libs and tools\cocoa-sdk.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$boot = Join-Path $PSScriptRoot 'cocoa-co\bootstrap\Cocoa.Cli.dll'
$compilerDir = Join-Path $root 'src\Cocoa.Co\Cocoa.Compiler'
$cliFile = Join-Path $root 'src\Cocoa.Co\Cli\Main.co'
$sdkDir = Join-Path $root 'src\Cocoa.SDK'
$sln = Join-Path $sdkDir 'Cocoa.SDK.cosln'

if (-not (Test-Path $boot)) { throw "bootstrap missing: $boot" }
if (-not (Test-Path $sln)) { throw "solution missing: $sln" }

# 1) Byte-exact master.co assembly (Ordinal sort + '\n' separator, same recipe as build-selfhost.ps1).
$paths = [string[]](Get-ChildItem -LiteralPath $compilerDir -Recurse -Filter '*.co' | ForEach-Object { $_.FullName })
[Array]::Sort($paths, [System.StringComparer]::Ordinal)
$master = Join-Path ([System.IO.Path]::GetTempPath()) 'cocoa-sdk-master.co'
$nl = [System.Text.Encoding]::UTF8.GetBytes("`n")
$fs = [System.IO.File]::Create($master)
try {
    foreach ($p in $paths) {
        $b = [System.IO.File]::ReadAllBytes($p)
        $fs.Write($b, 0, $b.Length); $fs.Write($nl, 0, $nl.Length)
    }
    $b = [System.IO.File]::ReadAllBytes($cliFile)
    $fs.Write($b, 0, $b.Length); $fs.Write($nl, 0, $nl.Length)
} finally { $fs.Close() }
Write-Output ("master.co: {0} files, {1} bytes" -f ($paths.Count + 1), (Get-Item $master).Length)

# 2) Compile the fresh self-host CLI (no C# frontend involved).
$work = Join-Path ([System.IO.Path]::GetTempPath()) 'cocoa-sdk-selfhost'
New-Item -ItemType Directory -Path $work -Force | Out-Null
$cli = Join-Path $work 'cli.dll'
Remove-Item $cli -ErrorAction SilentlyContinue
Write-Output "compiling self-host CLI with bootstrap ..."
& dotnet $boot compile $master $cli
if ($LASTEXITCODE -ne 0) { throw "self-host CLI compile failed (exit=$LASTEXITCODE)" }
if (-not (Test-Path $cli)) { throw "bootstrap compile produced no cli.dll" }

# 3) Build the SDK solution with the fresh self-host CLI.
Write-Output "building SDK with self-host CLI ..."
& dotnet $cli build $sln --no-incremental
if ($LASTEXITCODE -ne 0) { throw "SDK build failed (exit=$LASTEXITCODE)" }

# 4) Collect .coa outputs. The canonical self-host SDK aggregate goes to tools\cocoa-sdk.
#    NOTE: src\Cocoa.Cs\libs\*.coa are C#-track committed fixtures (rich symbols/bodies/props consumed by
#    the C# reference binder tests) and are deliberately NOT overwritten here.
$sdkOut = Join-Path $root 'tools\cocoa-sdk'
New-Item -ItemType Directory -Path $sdkOut -Force | Out-Null

$core = Join-Path $sdkDir 'System.Core\bin\Debug\System.Core.coa'
$immut = Join-Path $sdkDir 'System.Collections.Immutable\bin\Debug\System.Collections.Immutable.coa'
$collections = Join-Path $sdkDir 'System.Collections\bin\Debug\System.Collections.coa'
$io = Join-Path $sdkDir 'System.IO\bin\Debug\System.IO.coa'

Copy-Item $core (Join-Path $sdkOut 'System.Core.coa') -Force
if (Test-Path $immut) { Copy-Item $immut (Join-Path $sdkOut 'System.Collections.Immutable.coa') -Force }
if (Test-Path $collections) { Copy-Item $collections (Join-Path $sdkOut 'System.Collections.coa') -Force }
if (Test-Path $io) { Copy-Item $io (Join-Path $sdkOut 'System.IO.coa') -Force }

Write-Output "SDK build OK via self-host CLI (System.Core.coa=$((Get-Item $core).Length)B -> $sdkOut)"