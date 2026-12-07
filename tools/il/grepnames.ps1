param([string]$pat)
if (-not $env:DREDGE_DIR) { throw "DREDGE_DIR is not set: path to the DREDGE game folder" }
Add-Type -Path "$env:DREDGE_DIR\Mono.Cecil.dll"
$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$env:DREDGE_DIR\DREDGE_Data\Managed\Assembly-CSharp.dll")
function All($ts) { foreach ($x in $ts) { $x; if ($x.HasNestedTypes) { All $x.NestedTypes } } }
foreach ($t in (All $asm.MainModule.Types)) {
  if ($t.Name -match $pat) { "T $($t.FullName) : $($t.BaseType)" }
  foreach ($f in $t.Fields) { if ($f.Name -match $pat) { "F $($t.FullName).$($f.Name) : $($f.FieldType)" } }
}
