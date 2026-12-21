$ErrorActionPreference = 'Stop'
$gameRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$dllPath = Join-Path $gameRoot 'BepInEx/plugins/CitlaliMod/CitlaliMod.dll'
$configPath = Join-Path $gameRoot 'BepInEx/config/com.citlali.grannymod.cfg'
if (Get-Process Granny -ErrorAction SilentlyContinue) {
    throw 'Close Granny before applying the DLL patch.'
}
Add-Type -Path (Join-Path $gameRoot 'BepInEx/core/Mono.Cecil.dll')
$module = [Mono.Cecil.ModuleDefinition]::ReadModule($dllPath)
$tempPath = Join-Path $PSScriptRoot 'CitlaliMod.patched.dll'
try {
    $ctor = ($module.Types | Where-Object FullName -eq 'CitlaliMod.CitlaliInstance').Methods |
        Where-Object Name -eq '.ctor'
    $instructions = @($ctor.Body.Instructions)
    $gate = @($instructions | Where-Object {
        $_.OpCode.Name -eq 'ldsfld' -and $_.Operand.Name -eq 'MatchGrannyHeight'
    })
    if ($gate.Count -ne 1) { throw 'Unrecognized CitlaliMod DLL; no patch applied.' }
    $index = [Array]::IndexOf($instructions, $gate[0])
    $upper = $instructions[$index + 11]
    if ($upper.OpCode.Name -ne 'ldc.r4' -or
        $instructions[$index + 12].OpCode.Name -ne 'bge.un.s') {
        throw 'Unexpected height guard; no patch applied.'
    }
    if ([single]$upper.Operand -ne 2.0) { throw 'DLL is already patched or differs from the original.' }
    $oldDescription = 'Scale Citlali to the measured height of the original Granny mesh (clamped 1.1..2.0 m)'
    $newDescription = 'Scale Citlali to the measured height of the original Granny mesh, including gameplay scene scale (valid height 1.1..20 world units)'
    $load = ($module.Types | Where-Object FullName -eq 'CitlaliMod.Plugin').Methods |
        Where-Object Name -eq 'Load'
    $description = @($load.Body.Instructions | Where-Object {
        $_.OpCode.Name -eq 'ldstr' -and $_.Operand -eq $oldDescription
    })
    if ($description.Count -ne 1) { throw 'Unexpected config description; no patch applied.' }
    $backup = Join-Path $PSScriptRoot 'original'
    if (Test-Path $backup) { throw 'Original backup already exists; refusing to overwrite it.' }
    $null = New-Item -ItemType Directory -Path $backup
    Copy-Item -LiteralPath $dllPath -Destination (Join-Path $backup 'CitlaliMod.dll')
    Copy-Item -LiteralPath $configPath -Destination (Join-Path $backup 'com.citlali.grannymod.cfg')
    Copy-Item -LiteralPath (Join-Path $gameRoot 'BepInEx/LogOutput.log') -Destination (Join-Path $backup 'LogOutput.log')
    Get-FileHash -Algorithm SHA256 -LiteralPath $dllPath, $configPath |
        Format-List | Out-File (Join-Path $backup 'SHA256.txt')

    # Preserve the existing menu behavior and invalid-bounds fallback. Gameplay's
    # measured height (~4.84) must pass this guard instead of falling back to 1.28.
    $upper.Operand = [single]20.0
    $description[0].Operand = $newDescription
    $module.Write($tempPath)
} finally { $module.Dispose() }

& (Join-Path $PSScriptRoot 'Test-Scale.ps1') -DllPath $tempPath
Copy-Item -LiteralPath $tempPath -Destination $dllPath -Force
$config = [IO.File]::ReadAllText($configPath)
[IO.File]::WriteAllText($configPath, $config.Replace($oldDescription, $newDescription), [Text.UTF8Encoding]::new($false))
Write-Output 'Installed Citlali scale fix. Original files are saved in ModFixes/CitlaliScale/original.'
