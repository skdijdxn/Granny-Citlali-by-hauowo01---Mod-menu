$ErrorActionPreference = 'Stop'
if (Get-Process Granny -ErrorAction SilentlyContinue) { throw 'Close Granny before updating materials.' }
$gameRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
Add-Type -Path (Join-Path $gameRoot 'BepInEx/core/Mono.Cecil.dll')
$dll = Join-Path $gameRoot 'BepInEx/plugins/CitlaliMod/CitlaliMod.dll'
$module = [Mono.Cecil.ModuleDefinition]::ReadModule($dll)
$output = Join-Path $PSScriptRoot 'CitlaliMod.updated.dll'
try {
    $instance = $module.Types | Where-Object FullName -eq 'CitlaliMod.CitlaliInstance'
    $head = $instance.Methods | Where-Object Name -eq 'UpdateHeadVectors'
    $forward = @($head.Body.Instructions | Where-Object {
        $_.OpCode.Name -eq 'callvirt' -and $_.Operand.Name -eq 'get_forward'
    })
    if ($forward.Count -eq 1) {
        # DEF-spine.006's Y axis is the face front in this exported Blender rig.
        $old = $forward[0].Operand
        $up = [Mono.Cecil.MethodReference]::new('get_up', $old.ReturnType, $old.DeclaringType)
        $up.HasThis = $true
        $forward[0].Operand = $up
    } elseif (-not ($head.Body.Instructions | Where-Object { $_.Operand.Name -eq 'get_up' })) {
        throw 'Unrecognized head direction code'
    }

    $builder = $instance.Methods | Where-Object Name -eq 'BuildPrimoToonMaterial'
    $body = @($builder.Body.Instructions)
    # All original texture bindings and the special eye material remain in place.
    # Apply material-specific tuning to existing constant assignments.
    $values = @{
        '_FaceMapSoftness' = [single]0.025
        '_SpecMulti' = [single]0.32
        '_SpecMulti2' = [single]0.18
        '_Shininess2' = [single]12
        '_MTMapBrightness' = [single]1.7
        '_MTShininess' = [single]36
        '_MTSpecularScale' = [single]0.65
    }
    foreach ($key in $values.Keys) {
        $matches = @($body | Where-Object { $_.OpCode.Name -eq 'ldstr' -and $_.Operand -eq $key })
        if ($matches.Count -ne 1) { throw "Unrecognized material constant: $key" }
        $next = $body[[Array]::IndexOf($body, $matches[0]) + 1]
        if ($next.OpCode.Name -ne 'ldc.r4') { throw "Unexpected value for $key" }
        $next.Operand = $values[$key]
    }
    # A clean face silhouette avoids the expanded outline drawing across eyes/mouth.
    # Branches target these original instructions, so retain the block layout.
    foreach ($instruction in $body) {
        if ($instruction.Offset -ge 0x03be -and $instruction.Offset -lt 0x03fa -and
            $instruction.OpCode.Name -eq 'ldc.r4' -and [single]$instruction.Operand -eq 2) {
            $instruction.Operand = [single]0
        }
    }
    $module.Write($output)
} finally { $module.Dispose() }
Copy-Item -LiteralPath $output -Destination $dll -Force
[IO.File]::Delete($output)
$configPath = Join-Path $gameRoot 'BepInEx/config/com.citlali.grannymod.cfg'
$config = [IO.File]::ReadAllText($configPath)
$config = [regex]::Replace($config, '(?m)^OutlineWidth = .*$', 'OutlineWidth = 0.008')
$config = [regex]::Replace($config, '(?m)^EnvironmentLightingStrength = .*$', 'EnvironmentLightingStrength = 0.35')
[IO.File]::WriteAllText($configPath, $config, [Text.UTF8Encoding]::new($false))
Write-Output 'Updated face basis, softer face shadows, controlled specular and thin outlines.'
