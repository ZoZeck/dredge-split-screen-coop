param([string]$type)
Add-Type -Path "C:\Program Files (x86)\Steam\steamapps\common\DREDGE\Mono.Cecil.dll"
$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("C:\Program Files (x86)\Steam\steamapps\common\DREDGE\DREDGE_Data\Managed\Assembly-CSharp.dll")
function All($ts) { foreach ($x in $ts) { $x; if ($x.HasNestedTypes) { All $x.NestedTypes } } }
$t = All $asm.MainModule.Types | ? { $_.FullName -eq $type }
"base: $($t.BaseType)"
foreach ($f in $t.Fields) { "F $($f.FieldType) $($f.Name)" }
foreach ($m in $t.Methods) { "M $($m.Name) ($($m.Parameters.Count)) size=$(if($m.HasBody){$m.Body.CodeSize})" }
