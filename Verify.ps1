# Requires PowerShell on .NET 10+ for running the pure math tests.
param(
    [string]$SptRoot = 'D:\SPT5',
    [string]$Dll = (Join-Path $PSScriptRoot 'bin\Release\net10.0\BodyCamera.dll')
)
$ErrorActionPreference = 'Stop'
function Assert-Valid($Passed, $Message) {
    if (!$Passed) { throw $Message }
}
Add-Type -Path (Join-Path $SptRoot 'BepInEx\core\Mono.Cecil.dll')
$game = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $SptRoot 'BepInEx\interop\Assembly-CSharp.dll'))
$rs = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $SptRoot 'BepInEx\interop\RenderStack.dll'))
$mod = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($Dll)
try {
    $assembly = $mod.MainModule
    $loader = $assembly.GetType('BodyCamera.Loader')
    Assert-Valid ($loader.BaseType.Name -eq 'BasePlugin') 'Wrong plugin base'
    Assert-Valid ($mod.Name.Version.ToString() -eq '2.0.0.0') 'Unexpected version'
    $id = ($loader.CustomAttributes | Where-Object { $_.AttributeType.Name -eq 'BepInPlugin' }).ConstructorArguments
    Assert-Valid ($id[0].Value -ceq 'BodyCamera' -and $id[2].Value -ceq $mod.Name.Version.ToString(3)) 'Wrong plugin id or release version'
    $header = ($assembly.GetType('BodyCamera.BodyCamMenu').Methods | Where-Object Name -eq DrawWindow).Body.Instructions.Operand
    Assert-Valid ($header -contains ('v'+$id[2].Value)) 'Menu version does not match loader'
    Assert-Valid (!($assembly.Types.Name -match 'BodyCamRecoilProbe|BodyCamLookShake')) 'Development components present'
    Assert-Valid ($assembly.Resources.Count -eq 8) 'Missing embedded resources'
    $patches = @($assembly.Types | Where-Object { $_.BaseType.Name -eq 'ModulePatch' })
    Assert-Valid ($patches.Count -eq 25) 'Unexpected patch count'
    foreach ($patch in $patches) {
        $method = $patch.Methods | Where-Object Name -eq GetTargetMethod
        $code = $method.Body.Instructions
        $types = @($code | Where-Object { $_.OpCode.Name -eq 'ldtoken' } | ForEach-Object { $_.Operand.FullName })
        $name = ($code | Where-Object { $_.OpCode.Name -eq 'ldstr' } | Select-Object -First 1).Operand
        $class = $game.MainModule.GetType($types[0])
        if (!$class) { $class = $rs.MainModule.GetType($types[0]) }
        $targets = @($class.Methods | Where-Object { $_.Name -ceq $name -and !$_.IsStatic })
        if ($targets.Count -gt 1 -and $types.Count -gt 1) {
            $signature = ($types | Select-Object -Skip 1) -join ','
            $targets = @($targets | Where-Object { ($_.Parameters.ParameterType.FullName -join ',') -ceq $signature })
        }
        Assert-Valid ($targets.Count -eq 1) "Missing or ambiguous target $($patch.Name)"
        $target = $targets[0]
        if ($types.Count -gt 1 -and $types[1] -ne $types[0]) {
            $signature = ($types | Select-Object -Skip 1) -join ','
            Assert-Valid (($target.Parameters.ParameterType.FullName -join ',') -ceq $signature) "Wrong signature $target"
        }
        foreach ($hook in ($patch.Methods | Where-Object Name -Match '^(Prefix|Postfix|Finalizer)$')) {
            foreach ($arg in $hook.Parameters) {
                if ($arg.Name -eq '__state') {
                    Assert-Valid ($arg.ParameterType.FullName.TrimEnd('&') -ceq 'BodyCamera.IncomingCameraImpact') 'Invalid hit context'
                    Assert-Valid (($hook.Name -eq 'Prefix') -eq $arg.ParameterType.IsByReference) 'Invalid hit context direction'
                    continue
                }
                if ($name -eq 'AddForce' -and $arg.Name -match '^__(\d+)$') {
                    Assert-Valid ($target.Parameters[[int]$Matches[1]].Name -ceq 'camera' -and $arg.ParameterType.IsByReference) 'Expected camera argument only'
                }
                $expected = switch -Regex ($arg.Name) {
                    '^__instance$' { $class.FullName }
                    '^__result$' { $target.ReturnType.FullName }
                    '^__(\d+)$' { $target.Parameters[[int]$Matches[1]].ParameterType.FullName }
                    default { ($target.Parameters | Where-Object Name -CEQ $arg.Name).ParameterType.FullName }
                }
                if ($expected.EndsWith('&')) {
                    Assert-Valid ($arg.ParameterType.FullName -ceq $expected) "Byref mismatch $($patch.Name) $arg"
                }
                Assert-Valid ($arg.ParameterType.FullName.TrimEnd('&') -ceq $expected.TrimEnd('&')) "Bad hook argument $($patch.Name) $arg"
            }
        }
        Write-Output "OK $($class.FullName).$name"
    }
    $arrays = @($assembly.Types.Fields | Where-Object { $_.FieldType.FullName -match 'UnityEngine.RaycastHit' })
    Assert-Valid ($arrays.Count -eq 6) 'Expected six physics result buffers'
    foreach ($field in $arrays) {
        Assert-Valid ($field.FieldType.Name -like 'Il2CppStructArray*') "Temporary native copy would lose results in $field"
    }
    $hitType = $assembly.GetType('BodyCamera.IncomingCameraImpact')
    $begin = (($hitType.Methods | Where-Object Name -eq Begin).Body.Instructions.Operand -join ' ')
    Assert-Valid ($begin -match 'get_Running.*DisableGameHitShake.*get_MainPlayer.*Interop::Same') 'No local incoming-hit guard'
    $finish = (($hitType.Methods | Where-Object Name -eq Finish).Body.Instructions.Operand -join ' ')
    Assert-Valid ($finish -match '::_active.*_rotation.*RestoreChanges.*_position.*RestoreChanges') 'No incoming camera cleanup'
    foreach ($hookName in 'BodyCamHitShotPatch','IncomingReactionPatch') {
        $impactPatch = $assembly.GetType("BodyCamera.$hookName")
        $prefix = $impactPatch.Methods | Where-Object Name -eq Prefix
        Assert-Valid ($prefix.ReturnType.FullName -eq 'System.Void') 'Damage processing must run'
        $end = $impactPatch.Methods | Where-Object Name -eq Finalizer
        Assert-Valid (($end.CustomAttributes.AttributeType.Name -contains 'PatchFinalizerAttribute') -and ($end.Body.Instructions.Operand -match '::Finish')) 'Missing hit context finalizer'
    }
    Write-Output 'OK incoming hit scope, both camera arguments, local player and cleanup'
    $refs = @($assembly.GetMemberReferences() | ForEach-Object { $_.FullName })
    Assert-Valid (!($refs -match 'ScreenCapture::|CommandBuffer::|Texture2D::ReadPixels|Graphics::Blit|RenderTexture::set_active|Camera::AddCommandBuffer')) 'Unexpected screen processing'
    foreach ($ref in 'Camera::ResetCullingMatrix','CameraConstantBuffer::get_Position') {
        Assert-Valid ($refs -match $ref) "Missing render path $ref"
    }
    $guiCode = (($assembly.GetType('BodyCamera.Plugin').Methods | Where-Object Name -eq OnGUI).Body.Instructions.Operand -join ' ')
    Assert-Valid ($guiCode -match 'BodyCamOverlay::Draw.*BodyCamAimDot::Draw.*BodyCamMenu::OnGUI') 'F8 must be painted last'
    $font = $assembly.GetType('BodyCamera.BodyCamFont')
    $glyphs = ($font.Methods | Where-Object Name -eq Draw).Body.Instructions.Operand
    Assert-Valid ($glyphs -match 'OverlayCurve::Offset') 'Overlay text is not curved'
    $dot = $assembly.GetType('BodyCamera.BodyCamAimDot')
    Assert-Valid (!(($dot.Methods | Where-Object Name -eq Draw).Body.Instructions.Operand -match 'OverlayCurve::')) 'Aim dot shifted'
    $renderPatch = $assembly.GetType('BodyCamera.BodyCamCameraDataPatch')
    $hook = ($renderPatch.Methods | Where-Object Name -eq GetTargetMethod).Body.Instructions.Operand
    Assert-Valid (($hook -match 'Core.CameraRenderer') -and ($hook -match '^Render$')) 'Inlined camera hook'
    Write-Output 'OK direct overlay, unmodified aim dot, F8 order and CameraRenderer hook'
    $body = $assembly.GetType('BodyCamera.BodyCamBodyView')
    $legs = ($body.Methods | Where-Object Name -eq AddLegs).Body.Instructions.Operand
    Assert-Valid ($legs -match '::AddWanted') 'No independent leg renderer'
    Assert-Valid (!($legs -match 'get_shadowCastingMode')) 'Leg selection depends on shadow pass'
    $menu = $assembly.GetType('BodyCamera.BodyCamMenu')
    $styles = ($menu.Methods | Where-Object Name -eq EnsureStyles).Body.Instructions.Operand
    Assert-Valid (!($styles -match 'Segoe UI Semibold')) 'Unavailable font family'
    Write-Output 'OK leg selection, menu font and RenderStack position feedback'
    $draw = $menu.Methods | Where-Object Name -eq OnGUI
    Assert-Valid (!($draw.Body.Instructions.Operand -match 'BeginMenu|RenderTexture::set_active')) 'Menu redirected to texture'
    Assert-Valid (!($body.Methods.Name -contains 'SetObstructed')) 'Body still hidden near camera'
    Assert-Valid (!($assembly.GetType('BodyCamera.BodyCamState').Fields.Name -contains 'NearBody')) 'Old proximity flag'
    $mag = $assembly.GetType('BodyCamera.BodyCamMagCheck')
    $find = (($mag.Methods | Where-Object Name -eq FindCounterAnchor).Body.Instructions.Operand -join ' ')
    Assert-Valid ($find -match 'get_GunBaseTransform.*EFT.MagazineInHandsVisualController.*GetComponentInChildren.*get_transform.*_counterAnchor') 'Magazine visual binding missing'
    Assert-Valid ($game.MainModule.GetType('EFT.MagazineInHandsVisualController')) 'Magazine visual not available in installed game'
    $pos = (($mag.Methods | Where-Object Name -eq TryGetCounterPosition).Body.Instructions.Operand -join ' ')
    Assert-Valid ($pos -match '_counterAnchor.*_viewFrame.*get_frameCount.*get_position.*get_right.*_offsetX.*get_up.*_offsetY.*get_forward.*_offsetZ.*WorldToViewportPoint.*get_width.*get_height') 'Wrong magazine axes or screen conversion'
    Assert-Valid (!($pos -match 'MagTop|Lerp|get_main|LeftPalm')) 'Stale or estimated magazine anchor'
    $values = @(($mag.Methods | Where-Object Name -eq BindConfig).Body.Instructions | Where-Object { $_.OpCode.Name -eq 'ldc.r4' } | ForEach-Object Operand)
    Assert-Valid (($values[0] -eq -20) -and ($values[1] -eq 26.5) -and ($values[2] -eq -10)) 'Unexpected default magazine offsets'
    $panel = (($assembly.GetType('BodyCamera.BodyCamOverlay').Methods | Where-Object Name -eq DrawMagCheck).Body.Instructions.Operand -join ' ')
    Assert-Valid ($panel -match 'TryGetCounterPosition.*Clamp.*DrawFrame.*DrawVhs') 'Magazine panel is not anchored'
    $hide = (($mag.Methods | Where-Object Name -eq get_HideTarkovPanel).Body.Instructions.Operand -join ' ')
    Assert-Valid ($hide -match '_counterAnchor.*activeInHierarchy') 'Missing stock panel fallback'
    Write-Output 'OK visible magazine, local X/Y/Z offsets, active camera projection, stock UI fallback'
    $controls = $assembly.GetType('BodyCamera.BodyCamMovement')
    Assert-Valid (!($refs -match 'MovementContext::SetTilt|PlayerAnimatorSetTilt|MovementContext::set_SmoothedTilt')) 'Movement must not change tilt'
    Assert-Valid (!($patches.Name -contains 'BodyCamAxesPatch')) 'Old axes hook'
    $restoreCode = (($controls.Methods | Where-Object Name -eq ApplySpeed).Body.Instructions.Operand -join ' ')
    Assert-Valid ($restoreCode -match 'SetCharacterMovementSpeed.*set__speedMemo.*RaiseChangeSpeedEvent') 'Walk restoration not wired'
    $late = $assembly.GetType('BodyCamera.BodyCamLateUpdatePatch')
    Assert-Valid ($late.Methods.Body.Instructions.Operand -match 'BodyCamMagCheck::SetView') 'Missing active camera for counter'
    $view = $late.Methods | Where-Object { $_.HasBody -and ($_.Body.Instructions.Operand -match 'CameraClearance::SkipDeadZone') }
    $viewCode = $view.Body.Instructions.Operand -join ' '
    Assert-Valid ($viewCode -match 'SkipDeadZone.*GunDeadYaw.*GunDeadPitch.*DeadLastYaw.*DeadLastPitch.*DeadStill.*WeaponDeadOffset.*DeadZoneModeCfg') 'Stale camera dead zone on view change'
    $weapon = ($assembly.GetType('BodyCamera.BodyCamRecoil').Methods | Where-Object Name -eq ApplyWeaponDeadZone).Body.Instructions.Operand -join ' '
    Assert-Valid ($weapon -match 'ThirdPerson.*ThirdWeight.*SkipDeadZone.*WeaponDeadOffset') 'Weapon offset bypass missing'
    $poseCode = (($late.Methods | Where-Object Name -eq Postfix).Body.Instructions.Operand -join ' ')
    Assert-Valid ($poseCode -match 'get_SmoothedTilt.*get_ImpactActive.*LeanRoll::Filter.*BodyCamHit::Evaluate') 'Incoming hit must follow the base roll'
    $filterCode = (($assembly.GetType('BodyCamera.LeanRoll').Methods | Where-Object Name -eq Filter).Body.Instructions.Operand -join ' ')
    Assert-Valid (!($filterCode -match 'get_deltaTime|get_unscaledDeltaTime|::Lerp|::SmoothDamp|::MoveTowards|::IsSprinting')) 'Additional roll return in lean filter'
    $shake = ($late.Methods | Where-Object Name -eq CalculateCameraShake).Body.Instructions.Operand
    Assert-Valid ($shake -match 'CameraSteps::Observe') 'Step events disconnected'
    Assert-Valid ($shake -match 'ReadSprintFoot') 'Missing foot animation input'
    Assert-Valid (!($assembly.GetType('BodyCamera.BodyCamState').Fields.Name -match 'StepDistance|StepFallback|LastRealStepTime')) 'Estimated step state still present'
    $foot = ($late.Methods | Where-Object Name -eq ReadSprintFoot).Body.Instructions.Operand
    Assert-Valid ($foot -match 'Player::get_AnimatorFootstepSign') 'Missing EFT foot sign'
    $sign = $game.MainModule.GetType('EFT.Player').Methods | Where-Object Name -eq get_AnimatorFootstepSign
    Assert-Valid ($sign.IsPublic -and $sign.ReturnType.FullName -eq 'System.Single') 'Unexpected EFT foot property'
} finally {
    $mod.Dispose()
    $rs.Dispose()
    $game.Dispose()
}
# Only the isolated math, overlay and step logic types are executed. No Unity or native game code is run.
$math = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($Dll)).GetType('BodyCamera.CameraClearance')
function Invoke-Calculation($Name, [object[]]$Values) {
    $math.GetMethod($Name, [Reflection.BindingFlags]'Static,NonPublic').Invoke($null, $Values)
}
foreach ($blend in 0,0.00001,0.5,1) {
    Assert-Valid (Invoke-Calculation SkipDeadZone @($true,[float]$blend)) 'Third person dead zone active'
    Assert-Valid ((Invoke-Calculation SkipDeadZone @($false,[float]$blend)) -eq ($blend -gt 0)) 'Dead zone on transition to first person'
}
Write-Output 'OK camera and weapon dead zone bypass, ADS cut, return to first person'
foreach ($x in 0,0.5,1) {
    $side = Invoke-Calculation ShoulderSide @([float]$x)
    Assert-Valid ($side -eq (1-2*$x)) 'Shoulder direction'
}
$close = Invoke-Calculation Limit @([float]1.52,[float]0.19)
Assert-Valid ([Math]::Abs($close-0.16) -lt 0.0001) 'Wall clearance'
Assert-Valid ((Invoke-Calculation Follow @([float]1.52,$close,[float]0.016)) -eq $close) 'Wall collision delayed'
$curve = $math.Assembly.GetType('BodyCamera.OverlayCurve')
$nonPublic = [Reflection.BindingFlags]'Instance,NonPublic'
$ctor = $curve.GetConstructors($nonPublic)[0]
$offset = $curve.GetMethod('Offset',$nonPublic)
foreach ($resolution in @(@(1920,1080),@(2560,1440),@(3440,1440),@(1280,720))) {
    $w = [float]$resolution[0]
    $h = [float]$resolution[1]
    $zero = $ctor.Invoke(@($w,$h,[float]0))
    $half = $ctor.Invoke(@($w,$h,[float]0.5))
    $full = $ctor.Invoke(@($w,$h,[float]1))
    $edge = [float]($h/24)
    Assert-Valid ($offset.Invoke($zero,@([float]0,[float]0)) -eq 0) 'Overlay shifted at zero'
    Assert-Valid ($offset.Invoke($full,@([float]($w/2),[float]0)) -eq 0) 'Screen centre changed'
    Assert-Valid ($offset.Invoke($full,@([float]0,[float]0)) -eq $edge) 'Top left corner'
    Assert-Valid ($offset.Invoke($full,@($w,[float]0)) -eq $edge) 'Top right corner'
    Assert-Valid ($offset.Invoke($full,@($w,$h)) -eq (-$edge)) 'Bottom corner'
    Assert-Valid ($offset.Invoke($half,@($w,[float]0)) -eq ($edge/2)) 'Curve scale'
    Assert-Valid ($offset.Invoke($full,@([float]($w/4),[float]0)) -eq ($edge/4)) 'Expected curved row'
}
Write-Output 'OK overlay curvature at 0, 0.5 and 1 across four resolutions'
$walkType = $math.Assembly.GetType('BodyCamera.WalkSpeedMemory')
$rollType = $math.Assembly.GetType('BodyCamera.LeanRoll')
$inst = [Reflection.BindingFlags]'Instance,NonPublic'
$static = [Reflection.BindingFlags]'Static,NonPublic'
$take = $walkType.GetMethod('Observe',$inst)
$memory = [Activator]::CreateInstance($walkType,$true)
foreach ($value in 0,0.12,0.42,0.85,1.0) {
    $selected = [float]$value
    Assert-Valid (!$take.Invoke($memory,@($false,$true,$selected,[float]0.81))) 'Unexpected restore while walking'
    foreach ($tick in 1..8) {
        Assert-Valid (!$take.Invoke($memory,@($true,$false,[float]1,[float]1))) 'Changed sprint speed'
    }
    Assert-Valid (!$take.Invoke($memory,@($false,$false,[float]1,[float]1))) 'Early restore during state transition'
    Assert-Valid ($take.Invoke($memory,@($false,$true,[float]1,[float]1))) 'Missing sprint exit'
    Assert-Valid ($walkType.GetProperty('Speed',$inst).GetValue($memory) -eq $selected) 'Lost speed'
    Assert-Valid ($walkType.GetProperty('Memo',$inst).GetValue($memory) -eq [float]0.81) 'Lost CapsLock speed memo'
    Assert-Valid (!$take.Invoke($memory,@($false,$true,$selected,[float]0.81))) 'Repeated sprint exit'
}
$roll = [Activator]::CreateInstance($rollType,$true)
$filter = $rollType.GetMethod('Filter',$inst)
function Test-Roll([float]$Target,[float]$Animated,[float]$Raw,[bool]$Moving,[bool]$Impact=$false) {
    $filter.Invoke($roll,@($Target,$Animated,$Raw,$Moving,$Impact))
}
foreach ($side in -1,1) {
    $tilt = [float](5*$side)
    $base = [float](-9.5*$side)
    $walk = [float](-5.7*$side)
    Assert-Valid ((Test-Roll $tilt $tilt $base $false) -eq $base) 'Idle angle'
    Assert-Valid ((Test-Roll $tilt $tilt $walk $true) -eq $base) 'Lean faded when walking'
    foreach ($kick in -2.0,2.0) {
        $actual = Test-Roll $tilt $tilt ($walk+$kick) $true $true
        Assert-Valid ([Math]::Abs($actual - ($base+$kick)) -lt 0.0001) 'Hit hidden or doubled'
        Assert-Valid ((Test-Roll $tilt $tilt $walk $true) -eq $base) 'Hit changed walking angle'
        [void](Test-Roll $tilt $tilt $base $false)
        [void](Test-Roll $tilt $tilt ($base+$kick) $false $true)
        Assert-Valid ((Test-Roll $tilt $tilt $walk $true) -eq $base) 'Captured a hit as resting angle'
    }
    foreach ($fps in 30,60,144) {
        [void](Test-Roll $tilt $tilt $base $false)
        [void](Test-Roll $tilt $tilt $walk $true)
        Assert-Valid ((Test-Roll 0 $tilt $walk $true) -eq $base) 'Key release caused instant step'
        $count = [int]($fps*0.3)
        for ($i=0; $i -le $count; $i++) {
            $remaining = ($count-$i)/$count
            $actual = Test-Roll 0 ($tilt*$remaining) ($walk*$remaining) ($i -lt $count/2) ($i -lt 2)
            Assert-Valid ([Math]::Abs($actual - $base*$remaining) -lt 0.0001) "Native lean animation mismatch at $fps fps"
        }
        Assert-Valid ((Test-Roll 0 0 0.42 $true) -eq [float]0.42) 'Residual return after sprint'
    }
    [void](Test-Roll $tilt $tilt $base $false)
    [void](Test-Roll $tilt $tilt $walk $true)
    Assert-Valid ((Test-Roll (-$tilt) (-$tilt) (-$walk) $true) -eq (-$walk)) 'Opposite lean inherited old roll'
    Assert-Valid ((Test-Roll 0 0 0 $false) -eq 0) 'Lean did not reset'
}
Write-Output 'OK Q/E release, sprint recovery, reversal and incoming hits on both sides at 30/60/144 fps'
Write-Output 'OK speed memory, CapsLock memo, native lean and walking roll'
$stepsType = $math.Assembly.GetType('BodyCamera.CameraSteps')
$observe = $stepsType.GetMethod('Observe',[Reflection.BindingFlags]'Instance,NonPublic')
function Test-StepEvent([bool]$Sprint,[bool]$Moving,[bool]$Grounded,[float]$Foot,[bool]$Sound,[float]$Now) {
    $observe.Invoke($steps, [object[]]@($Sprint,$Moving,$Grounded,$Foot,$Sound,$Now))
}
$steps = [Activator]::CreateInstance($stepsType,$true)
Assert-Valid (!(Test-StepEvent $false $true $true -1 $false 0)) 'Foot sign must not affect walking'
Assert-Valid (!(Test-StepEvent $false $true $true 1 $false 1)) 'Silent walk created a step'
Assert-Valid (Test-StepEvent $false $true $true 1 $true 1.5) 'Real walk event lost'
Assert-Valid (!(Test-StepEvent $true $true $true 1 $false 2)) 'Sprint entry created a step'
Assert-Valid (!(Test-StepEvent $true $true $true 0 $false 2.1)) 'Neutral pose created a step'
Assert-Valid (Test-StepEvent $true $true $true -1 $false 2.3) 'Animation step lost'
Assert-Valid (!(Test-StepEvent $true $true $true -1 $true 2.4)) 'Echo from step sound'
Assert-Valid (Test-StepEvent $true $true $true 1 $true 2.6) 'Coincident events lost'
Assert-Valid (!(Test-StepEvent $true $true $false -1 $false 3)) 'Airborne change triggered nod'
Assert-Valid (!(Test-StepEvent $true $false $true 1 $true 4)) 'Idle step'
Assert-Valid (!(Test-StepEvent $true $true $true -1 $false 5)) 'Stale foot retained'
Assert-Valid (!(Test-StepEvent $true $true $true -1 $false 60)) 'Elapsed time generated a step'
Assert-Valid (Test-StepEvent $true $true $true -1 $true 60.3) 'Audio step without sign changes lost'
Assert-Valid (!(Test-StepEvent $true $true $true 1 $false 60.34)) 'Animation echoed audio'
foreach ($fps in 30,60,144) {
    foreach ($source in 'sound','animation','both','neither') {
        $steps = [Activator]::CreateInstance($stepsType,$true)
        $count = 0
        $foot = 1
        $period = [int][math]::Round($fps*0.3)
        for ($frame=0; $frame -le 12*$period+2; $frame++) {
            if ($frame -gt 0 -and $frame % $period -eq 0 -and $source -in 'animation','both') { $foot = -$foot }
            $sound = $frame -ge $period -and $frame % $period -eq 2 -and $source -in 'sound','both'
            if (Test-StepEvent $true $true $true $foot $sound ($frame/$fps)) { $count++ }
        }
        $expected = if ($source -eq 'neither') {0} else {12}
        Assert-Valid ($count -eq $expected) "Sprint $source at $fps fps, counted $count of $expected"
    }
}
Write-Output 'OK walk events and sprint animation, audio, combined and silent sequences at 30/60/144 fps'
foreach ($fps in 30,60,144) {
    $d = $close
    for ($i=0; $i -lt $fps; $i++) {
        $d = Invoke-Calculation Follow @($d,[float]1.52,[float](1/$fps))
    }
    Assert-Valid ($d -gt 1.50 -and $d -le 1.52) "Wall recovery at $fps fps"
}
foreach ($hits in -5,-1,0,1,5) {
    $angle = Invoke-Calculation CornerTarget @($hits,5,[float]0,[float]0.016)
    Assert-Valid ([math]::Abs($angle + $hits/5) -lt 0.00001) 'Corner direction'
}
Write-Output 'OK camera clearance, shoulders, wall recovery, tilt, menu, physics arrays, resources and 25 patch targets.'
