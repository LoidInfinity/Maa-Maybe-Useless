#requires -Version 7
param([Parameter(Mandatory)][string]$Source,[Parameter(Mandatory)][string]$Bridge,
      [Parameter(Mandatory)][string]$Output,[Parameter(Mandatory)][string]$CecilPath)
$ErrorActionPreference='Stop'
Add-Type -Path $CecilPath
$module=[Mono.Cecil.ModuleDefinition]::ReadModule($Source)
$plugin=[Mono.Cecil.ModuleDefinition]::ReadModule($Bridge)
try {
$spec=Get-Content "$PSScriptRoot/../manifest.json" -Raw | ConvertFrom-Json
$version=$module.Assembly.Name.Version.ToString(3)
$hostSpec=$spec.Hosts | Where-Object Version -eq $version
if (!$hostSpec -or $plugin.Assembly.Name.Name -ne 'Maybe.Bridge') { throw 'Unknown build' }
$op=[Mono.Cecil.Cil.OpCodes]
$tool=$module.GetType('MaaWpfGui.ViewModels.UI.ToolboxViewModel')
$proxy=$module.GetType('MaaWpfGui.Main.AsstProxy')
function Get-SingleMethod($type,[string]$name) {
    $found=@($type.Methods|Where-Object Name -eq $name)
    if($found.Count -ne 1) { throw "Expected a unique $name" }
    $found[0]
}
$init=Get-SingleMethod $tool '.ctor'
$badge=Get-SingleMethod $tool 'get_IsStrongholdProtocolBadgeMode'
$tip=Get-SingleMethod $tool 'GetStrongholdProtocolTip'
$start=Get-SingleMethod $proxy 'AsstStrongholdProtocol'
$i=$init.Body.Instructions
$j=$i.IndexOf(($i|Where-Object Operand -eq 'badge'))
$tipCall=$tip.Body.Instructions | Where-Object {$_.Operand.Name -eq 'GetRegulationBadgeTip'}
if($j -lt 4 -or !$tipCall) { throw 'Unexpected tool layout' }
$hash=(Get-FileHash -LiteralPath $Source).Hash
if ($hash -ne $hostSpec.StockGui) {throw 'Unrecognized MAA.dll'}
$planner=$plugin.GetType('Maybe.Bridge')
function Resolve-BridgeMethod([string]$name) {
    $method = $planner.Methods | Where-Object Name -eq $name
    if (!$method) {throw "Missing $name"}
    return $module.ImportReference($method)
}
$op=[Mono.Cecil.Cil.OpCodes]
$ctor=($module.Types|Where-Object Name -eq InfrastTaskUserControl).Methods|Where-Object Name -eq '.ctor'
$il=$ctor.Body.GetILProcessor()
$ret=$ctor.Body.Instructions|Where-Object {$_.OpCode.Name -eq 'ret'}
$il.InsertBefore($ret,$il.Create($op::Ldarg_0))
$il.InsertBefore($ret,$il.Create($op::Call,(Resolve-BridgeMethod 'Attach')))
$serialize=($module.GetTypes() | Where-Object FullName -match 'InfrastTaskUserControlModel/ISerialize$').Methods[0]
$code=$serialize.Body.Instructions
$append=$code|Where-Object {$_.Operand.Name -eq 'AsstAppendTaskWithEncoding'}
$single=$code|Where-Object {$_.Operand.Name -eq 'FromSingle'}
$begin=$code.IndexOf($append)
$end=$code.IndexOf($single)
if ($begin -lt 0 -or $end -le $begin -or $single.Next.OpCode.Name -ne 'stloc.s') { throw 'Unknown Infrast IL' }
# Replace the append call and tuple conversion with our two-ID serializer.
$append.OpCode=$op::Call
$append.Operand=(Resolve-BridgeMethod 'Append')
foreach($k in ($begin+1)..$end) { $code[$k].OpCode=$op::Nop; $code[$k].Operand=$null }
$proc=($module.Types | Where-Object Name -eq OperProgressTaskUserControlModel).Methods|Where-Object Name -eq ProcOperProgressMsg
$il=$proc.Body.GetILProcessor()
$first=$proc.Body.Instructions[0]
$il.InsertBefore($first,$il.Create($op::Ldarg_2))
$il.InsertBefore($first,$il.Create($op::Call,(Resolve-BridgeMethod 'Owns')))
$il.InsertBefore($first,$il.Create($op::Brfalse_S,$first))
$il.InsertBefore($first,$il.Create($op::Ret))

# Only the queued Update Data call is redirected. The toolbox, the API
# import path and the original trigger-interval checks keep their behavior.
$box=($module.Types | Where-Object Name -eq UserDataUpdateTaskUserControl)
$ctor=Get-SingleMethod $box '.ctor'
$il=$ctor.Body.GetILProcessor()
$ret=$ctor.Body.Instructions | Where-Object {$_.OpCode.Name -eq 'ret'}
$il.InsertBefore($ret,$il.Create($op::Ldarg_0))
$il.InsertBefore($ret,$il.Create($op::Call,(Resolve-BridgeMethod 'AttachBox')))
$queue=($module.GetTypes() | Where-Object FullName -match 'UserDataUpdateTaskUserControlModel/ISerialize$').Methods
$send=@($queue.Body.Instructions | Where-Object {$_.Operand.Name -eq 'StartOperBoxRecognitionTask'})
if ($send.Count -ne 1 -or $send[0].Operand.Parameters.Count -ne 1) {throw 'Unsupported Update Data task'}
$send[0].OpCode=$op::Call
$send[0].Operand=(Resolve-BridgeMethod 'QueueBox')
$parse=Get-SingleMethod $tool 'OperBoxParse'
if ($parse.Parameters.Count -ne 3) {throw 'Unsupported OperBox callback'}
$il=$parse.Body.GetILProcessor()
$first=$parse.Body.Instructions[0]
foreach($arg in $op::Ldarg_1,$op::Ldarg_2,$op::Ldarg_3) { $il.InsertBefore($first,$il.Create($arg)) }
$il.InsertBefore($first,$il.Create($op::Call,(Resolve-BridgeMethod 'ReadBox')))

# Keep stock behavior in the absence of a registered extension.
if ($i[$j-4].OpCode.Name -ne 'ldc.i4.2' -or $i[$j+12].OpCode.Name -ne 'newobj' -or
    $i[$j+13].Operand.Name -ne '<StrongholdProtocolModeList>k__BackingField') { throw 'Mode layout changed' }
$il=$init.Body.GetILProcessor()
$il.InsertBefore($i[$j+12],$il.Create($op::Call,(Resolve-BridgeMethod Modes)))
$getMode=Get-SingleMethod $tool get_StrongholdProtocolMode
$il=$badge.Body.GetILProcessor()
$at=$badge.Body.Instructions[4]
if ($at.OpCode.Name -ne 'ret') { throw 'Badge layout changed' }
$il.InsertBefore($at,$il.Create($op::Ldarg_0))
$il.InsertBefore($at,$il.Create($op::Call,$getMode))
$il.InsertBefore($at,$il.Create($op::Call,(Resolve-BridgeMethod IsBadge)))
$il=$tip.Body.GetILProcessor()
$scoreKey=$tip.Body.Instructions | Where-Object Operand -eq 'Toolbox.MiniGame.StrongholdProtocol.Regulation.Tip.Score'
$scoreCall=$scoreKey.Next
while ($scoreCall -and $scoreCall.OpCode.Name -in 'ldnull','ldc.i4.0','ldc.i4.1') { $scoreCall=$scoreCall.Next }
if ($scoreCall.Operand.Name -ne 'GetString') { throw "Score hint layout changed ($scoreCall)" }
foreach ($call in @($tipCall,$scoreCall)) {
    $at=$call.Next
    $il.InsertBefore($at,$il.Create($op::Ldarg_0))
    $il.InsertBefore($at,$il.Create($op::Call,$getMode))
    $il.InsertBefore($at,$il.Create($op::Call,(Resolve-BridgeMethod Hint)))
}
$load=Get-SingleMethod $proxy AsstLoadResource
if (!$load.IsStatic -or $start.Parameters[0].Name -ne 'mode') {throw 'Unexpected proxy signature'}
$il=$start.Body.GetILProcessor()
$at=$start.Body.Instructions[0]
$stock=$il.Create($op::Pop)
$il.InsertBefore($at,$il.Create($op::Ldarg_0))
$il.InsertBefore($at,$il.Create($op::Ldarg_1))
$il.InsertBefore($at,$il.Create($op::Ldarg_2))
$il.InsertBefore($at,$il.Create($op::Call,(Resolve-BridgeMethod StartSimulation)))
$il.InsertBefore($at,$il.Create($op::Dup))
$il.InsertBefore($at,$il.Create($op::Ldc_I4_M1))
$il.InsertBefore($at,$il.Create($op::Beq,$stock))
$il.InsertBefore($at,$il.Create($op::Ret))
$il.InsertBefore($at,$stock)
$skip=$il.Create($op::Pop)
$il.InsertBefore($at,$il.Create($op::Ldarga,$start.Parameters[0]))
$il.InsertBefore($at,$il.Create($op::Call,(Resolve-BridgeMethod Profile)))
$il.InsertBefore($at,$il.Create($op::Dup))
$il.InsertBefore($at,$il.Create($op::Brfalse,$skip))
$il.InsertBefore($at,$il.Create($op::Call,$load))
$il.InsertBefore($at,$il.Create($op::Brtrue,$at))
$il.InsertBefore($at,$il.Create($op::Ldc_I4_0))
$il.InsertBefore($at,$il.Create($op::Ret))
$il.InsertBefore($at,$skip)

# Load the shared dispatcher before JIT-compiling any method that references it.
$name='Maybe.Bridge.dll'
$module.Resources.Add([Mono.Cecil.EmbeddedResource]::new($name,[Mono.Cecil.ManifestResourceAttributes]::Private,[IO.File]::ReadAllBytes($Bridge)))
$container=$module.GetType('<Module>')
if ($container.Methods.Name -contains '.cctor') { throw 'Module already has an initializer' }
$attr=[Mono.Cecil.MethodAttributes]'Private,Static,HideBySig,SpecialName,RTSpecialName'
$bootstrap=[Mono.Cecil.MethodDefinition]::new('.cctor',$attr,$module.TypeSystem.Void)
$container.Methods.Add($bootstrap)
$il=$bootstrap.Body.GetILProcessor()
$alc=[System.Runtime.Loader.AssemblyLoadContext]
$asm=[Reflection.Assembly]
$il.Emit($op::Call,$module.ImportReference($alc.GetMethod('get_Default')))
$il.Emit($op::Call,$module.ImportReference($asm.GetMethod('GetExecutingAssembly')))
$il.Emit($op::Ldstr,$name)
$il.Emit($op::Callvirt,$module.ImportReference($asm.GetMethod('GetManifestResourceStream',[type[]]@([string]))))
$il.Emit($op::Callvirt,$module.ImportReference($alc.GetMethod('LoadFromStream',[type[]]@([IO.Stream]))))
$il.Emit($op::Pop)
$il.Emit($op::Ret)
$module.Write($Output)
} finally {
    $module.Dispose()
    $plugin.Dispose()
}
