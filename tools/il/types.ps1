param([string]$pat)
Add-Type -Path "C:\Program Files (x86)\Steam\steamapps\common\DREDGE\Mono.Cecil.dll"
$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly("C:\Program Files (x86)\Steam\steamapps\common\DREDGE\DREDGE_Data\Managed\Assembly-CSharp.dll")
$asm.MainModule.Types | ? { $_.Name -match $pat } | % { "$($_.FullName) : $($_.BaseType)" }
