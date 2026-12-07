param([string]$pat)
if (-not $env:DREDGE_DIR) { throw "DREDGE_DIR is not set: path to the DREDGE game folder" }
Add-Type -Path "$env:DREDGE_DIR\Mono.Cecil.dll"
$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("$env:DREDGE_DIR\DREDGE_Data\Managed\Assembly-CSharp.dll")
$asm.MainModule.Types | ? { $_.Name -match $pat } | % { "$($_.FullName) : $($_.BaseType)" }
