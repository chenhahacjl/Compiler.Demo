# Independent self-hosting build (no C# frontend dependency)
# Uses the frozen self-host bootstrap (tools/cocoa-co/bootstrap/Cocoa.Cli.dll) to compile the
# full Co source tree (Cocoa.Compiler + Cli/Main.co) into a fresh cli.dll, then verifies
# byte-for-byte fixpoint (fresh == bootstrap). Requires only .NET 9 runtime + PowerShell.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$bootDir = Join-Path $PSScriptRoot 'cocoa-co\bootstrap'
$boot = Join-Path $bootDir 'Cocoa.Cli.dll'
$compilerDir = Join-Path $root 'src\Cocoa.Co\Cocoa.Compiler'
$cliFile = Join-Path $root 'src\Cocoa.Co\Cli\Main.co'

if (-not (Test-Path $boot)) { throw "bootstrap missing: $boot" }
if (-not (Test-Path $cliFile)) { throw "CLI source missing: $cliFile" }

# 1) Byte-exact source concatenation (Ordinal sort + '\n' separator, matching FixpointProbe/SelfHostCliProbe)
$paths = [string[]](Get-ChildItem -LiteralPath $compilerDir -Recurse -Filter '*.co' | ForEach-Object { $_.FullName })
[Array]::Sort($paths, [System.StringComparer]::Ordinal)
$master = Join-Path ([System.IO.Path]::GetTempPath()) 'cocoa-selfhost-master.co'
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

# 2) Compile with bootstrap (no C# frontend involved)
$out = Join-Path ([System.IO.Path]::GetTempPath()) 'cocoa-selfhost-out.dll'
Remove-Item $out -ErrorAction SilentlyContinue
Write-Output "compiling with bootstrap (self-host) ..."
& dotnet $boot compile $master $out
if ($LASTEXITCODE -ne 0) { throw "bootstrap compile failed (exit=$LASTEXITCODE)" }
if (-not (Test-Path $out)) { throw "bootstrap compile produced no output: $out" }

# 3) Fixpoint verification: fresh output == bootstrap, byte-for-byte
$h1 = (Get-FileHash $boot -Algorithm SHA256).Hash
$h2 = (Get-FileHash $out -Algorithm SHA256).Hash
$b1 = (Get-Item $boot).Length; $b2 = (Get-Item $out).Length
Write-Output ("BOOTSTRAP FIXPOINT: bootstrap={0}B out={1}B sha256_equal={2}" -f $b1, $b2, ($h1 -eq $h2))
if ($h1 -ne $h2) { throw "FIXPOINT FAILED: self-host output differs from bootstrap" }
Write-Output 'SELFHOST BUILD OK: full Co corpus compiles itself independently and reproduces bit-for-bit'
