param([string]$type)
if (-not $env:DREDGE_DIR) { throw "DREDGE_DIR is not set: path to the DREDGE game folder" }
Add-Type -Path "$env:DREDGE_DIR\Mono.Cecil.dll"
$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$env:DREDGE_DIR\DREDGE_Data\Managed\Assembly-CSharp.dll")
function All($ts) { foreach ($x in $ts) { $x; if ($x.HasNestedTypes) { All $x.NestedTypes } } }
$t = All $asm.MainModule.Types | ? { $_.FullName -eq $type }
"base: $($t.BaseType)"
foreach ($f in $t.Fields) { "F $($f.FieldType) $($f.Name)" }
foreach ($m in $t.Methods) { "M $($m.Name) ($($m.Parameters.Count)) size=$(if($m.HasBody){$m.Body.CodeSize})" }
