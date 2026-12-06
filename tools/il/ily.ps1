param([string]$type, [string[]]$methods)
Add-Type -Path "C:\Program Files (x86)\Steam\steamapps\common\DREDGE\Mono.Cecil.dll"
$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("C:\Program Files (x86)\Steam\steamapps\common\DREDGE\DREDGE_Data\Managed\YarnSpinner.Unity.dll")
function All($ts) { foreach ($x in $ts) { $x; if ($x.HasNestedTypes) { All $x.NestedTypes } } }
$t = All $asm.MainModule.Types | ? { $_.FullName -eq $type }
foreach ($m in $t.Methods) { if ($methods -contains $m.Name -and $m.HasBody) { "=== $($m.FullName)"; foreach ($i in $m.Body.Instructions) { "$($i.Offset): $($i.OpCode) $($i.Operand)" } } }
