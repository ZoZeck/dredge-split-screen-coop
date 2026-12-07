param([string]$type, [string[]]$methods)
if (-not $env:DREDGE_DIR) { throw "DREDGE_DIR is not set: path to the DREDGE game folder" }
Add-Type -Path "$env:DREDGE_DIR\Mono.Cecil.dll"
$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$env:DREDGE_DIR\DREDGE_Data\Managed\YarnSpinner.Unity.dll")
function All($ts) { foreach ($x in $ts) { $x; if ($x.HasNestedTypes) { All $x.NestedTypes } } }
$t = All $asm.MainModule.Types | ? { $_.FullName -eq $type }
foreach ($m in $t.Methods) { if ($methods -contains $m.Name -and $m.HasBody) { "=== $($m.FullName)"; foreach ($i in $m.Body.Instructions) { "$($i.Offset): $($i.OpCode) $($i.Operand)" } } }
