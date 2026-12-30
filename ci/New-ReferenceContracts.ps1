[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Compiler,
    [Parameter(Mandatory)][string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$runtime = @('mscorlib', 'System', 'System.Core') | ForEach-Object { Join-Path $framework "$_.dll" }
$references = @($runtime | ForEach-Object { '/reference:' + $_ })
# Compile in dependency order. /refonly omits executable method bodies.
$assemblies = 'UnityEngine.CoreModule', 'UnityEngine', 'UnityEngine.InputLegacyModule',
    'UnityEngine.IMGUIModule', 'Rewired_Core', 'com.rlabrecque.steamworks.net', 'Assembly-CSharp'
$files = @($runtime)
foreach ($name in $assemblies) {
    $dll = Join-Path $OutputDirectory "$name.dll"
    $source = Join-Path $PSScriptRoot "references\$name.cs"
    & $Compiler /nologo /noconfig /nostdlib+ /target:library /deterministic+ /refonly /nowarn:0660,0661 "/out:$dll" @references $source | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Could not compile the $name reference contract." }
    $files += $dll
    $references += '/reference:' + $dll
}
$files
