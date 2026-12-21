param(
    [string]$DllPath = (Join-Path $PSScriptRoot '../../BepInEx/plugins/CitlaliMod/CitlaliMod.dll')
)
$ErrorActionPreference = 'Stop'
Add-Type -Path (Join-Path $PSScriptRoot '../../BepInEx/core/Mono.Cecil.dll')
$module = [Mono.Cecil.ModuleDefinition]::ReadModule((Resolve-Path $DllPath).Path)
try {
    $ctor = ($module.Types | Where-Object FullName -eq 'CitlaliMod.CitlaliInstance').Methods |
        Where-Object Name -eq '.ctor'
    $instructions = @($ctor.Body.Instructions)
    $start = @($instructions | Where-Object {
        $_.OpCode.Name -eq 'ldsfld' -and $_.Operand.Name -eq 'MatchGrannyHeight'
    })
    $end = @($instructions | Where-Object {
        $_.OpCode.Name -eq 'ldsfld' -and $_.Operand.Name -eq 'AlignFeet'
    })
    if ($start.Count -ne 1 -or $end.Count -ne 1) { throw 'Unrecognized height-selection code' }
    $block = @($instructions | Where-Object {
        $_.Offset -ge $start[0].Offset -and $_.Offset -lt $end[0].Offset
    })

    # Execute the actual DLL's height-selection IL in a small CLR method.
    # Only Unity bounds and BepInEx config reads become arguments, so no game is needed.
    $method = [Reflection.Emit.DynamicMethod]::new('SelectCitlaliHeight', [single],
        [type[]]@([bool], [single], [single]))
    $il = $method.GetILGenerator()
    $null = $il.DeclareLocal([single])
    $il.Emit([Reflection.Emit.OpCodes]::Ldarg_2)
    $il.Emit([Reflection.Emit.OpCodes]::Stloc_0)
    $labels = @{}
    foreach ($instruction in @($block) + @($end[0])) {
        $labels[$instruction.Offset] = $il.DefineLabel()
    }
    foreach ($instruction in $block) {
        $il.MarkLabel($labels[$instruction.Offset])
        switch ($instruction.OpCode.Name) {
            'ldsfld' {
                if ($instruction.Operand.Name -ne 'MatchGrannyHeight') { throw 'Unexpected config read' }
                $il.Emit([Reflection.Emit.OpCodes]::Ldarg_0)
            }
            'callvirt' {
                if ($instruction.Operand.Name -ne 'get_Value') { throw 'Unexpected virtual call' }
            }
            'ldloca.s' { $il.Emit([Reflection.Emit.OpCodes]::Ldarg_1) }
            'call' {
                if ($instruction.Operand.FullName -ne 'UnityEngine.Vector3 UnityEngine.Bounds::get_size()') {
                    throw 'Unexpected Unity call'
                }
            }
            'ldfld' {
                if ($instruction.Operand.FullName -ne 'System.Single UnityEngine.Vector3::y') {
                    throw 'Unexpected bounds field'
                }
            }
            'ldc.r4' { $il.Emit([Reflection.Emit.OpCodes]::Ldc_R4, [single]$instruction.Operand) }
            'brfalse.s' { $il.Emit([Reflection.Emit.OpCodes]::Brfalse, $labels[$instruction.Operand.Offset]) }
            'ble.un.s' { $il.Emit([Reflection.Emit.OpCodes]::Ble_Un, $labels[$instruction.Operand.Offset]) }
            'bge.un.s' { $il.Emit([Reflection.Emit.OpCodes]::Bge_Un, $labels[$instruction.Operand.Offset]) }
            'stloc.s' { $il.Emit([Reflection.Emit.OpCodes]::Stloc_0) }
            default { throw "Unsupported height-selection instruction: $instruction" }
        }
    }
    $il.MarkLabel($labels[$end[0].Offset])
    $il.Emit([Reflection.Emit.OpCodes]::Ldloc_0)
    $il.Emit([Reflection.Emit.OpCodes]::Ret)
    $selectHeight = $method.CreateDelegate([Func[bool,single,single,single]])
    $cases = @(
        @{ Name = 'Menu keeps its existing height'; Enabled = $true; Height = 1.28; Expected = 1.28 },
        @{ Name = 'Gameplay uses measured height'; Enabled = $true; Height = 4.84; Expected = 4.84 },
        @{ Name = 'Two-unit scene is supported'; Enabled = $true; Height = 2.0; Expected = 2.0 },
        @{ Name = 'Disabled matching uses configured height'; Enabled = $false; Height = 4.84; Expected = 1.28 },
        @{ Name = 'Zero bounds use fallback'; Enabled = $true; Height = 0; Expected = 1.28 },
        @{ Name = 'NaN bounds use fallback'; Enabled = $true; Height = [single]::NaN; Expected = 1.28 },
        @{ Name = 'Infinite bounds use fallback'; Enabled = $true; Height = [single]::PositiveInfinity; Expected = 1.28 },
        @{ Name = 'Implausible bounds use fallback'; Enabled = $true; Height = 100; Expected = 1.28 }
    )
    $failed = 0
    foreach ($case in $cases) {
        $actual = $selectHeight.Invoke($case.Enabled, [single]$case.Height, [single]1.28)
        if ([Math]::Abs($actual - $case.Expected) -gt 0.00001) {
            Write-Output "FAIL: $($case.Name): expected $($case.Expected), got $actual"
            $failed++
        } else { Write-Output "PASS: $($case.Name)" }
    }
    $menuRatio = $selectHeight.Invoke($true, 1.28, 1.28) * 0.82 / 1.28
    $gameRatio = $selectHeight.Invoke($true, 4.84, 1.28) * 0.82 / 4.84
    if ([Math]::Abs($menuRatio - $gameRatio) -gt 0.00001) {
        Write-Output "FAIL: Citlali/Granny ratio differs: menu=$menuRatio gameplay=$gameRatio"
        $failed++
    } else { Write-Output 'PASS: Menu and gameplay preserve the same Citlali/Granny ratio' }
    if ($failed) { throw "$failed scale regression checks failed" }
    Write-Output 'PASS: All 9 scale regression checks'
} finally { $module.Dispose() }
