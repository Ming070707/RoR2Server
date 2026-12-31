$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$out=Join-Path $root 'output\chests-1511'
Add-Type -Path "$PSScriptRoot\Build\bin\Release\net9.0\Mono.Cecil.dll"
$reader=[Mono.Cecil.ReaderParameters]::new()
$reader.InMemory=$true
$base=[Mono.Cecil.AssemblyDefinition]::ReadAssembly("$root\output\lobby-survivors\fixed.dll",$reader)
$trial=[Mono.Cecil.AssemblyDefinition]::ReadAssembly("$out\candidate\RoR2.dll",$reader)
function Get-BodyText($module,[string]$name){
    $type,$method=$name.Split('.')
    $found=@($module.GetType("RoR2.$type").Methods|Where-Object Name -eq $method)
    if($found.Count -ne 1){throw "Could not compare $name"}
    $found[0].FullName
    foreach($instruction in $found[0].Body.Instructions){$instruction.ToString()}
}
try {
    $mod=$trial.MainModule
    if($mod.GetType('ShareItemPatch.Patcher') -or $mod.AssemblyReferences.Name -contains 'BenchClock' -or $mod.AssemblyReferences.Name -notcontains 'PersonalChests'){throw 'Wrong server build'}
    foreach($name in 'ItemDef.AttemptGrant','EquipmentDef.AttemptGrant','GenericPickupController.AttemptGrant',
        'Inventory.OnSerialize','Inventory.OnDeserialize','PurchaseInteraction.OnSerialize','PurchaseInteraction.OnDeserialize',
        'ChestBehavior.OnSerialize','ChestBehavior.OnDeserialize','ChestBehavior.Open','ChestBehavior.Roll','ChestBehavior.ItemDrop',
        'Chat.CCSay','Console.RunConfigsAfterLoad','RoR2Application.Update'){
        $original=(Get-BodyText $base.MainModule $name) -join "`n"
        $new=(Get-BodyText $mod $name) -join "`n"
        if($original -cne $new){throw "Unexpected change to $name"}
        Write-Output "Preserved $name"
    }
    foreach($name in 'PurchaseInteraction','ChestBehavior','Inventory'){
        $src=$base.MainModule.GetType("RoR2.$name")
        $dst=$mod.GetType("RoR2.$name")
        if(($src.Fields.FullName -join ',') -cne ($dst.Fields.FullName -join ',')){throw "Network field changes for $name"}
    }
    foreach($name in 'LobbySurvivors.dll','PersonalChests.dll'){
        if((Get-FileHash "$out\candidate\$name").Hash -ne (Get-FileHash "$out\personal\$name").Hash){throw "Different helper $name"}
    }
    Write-Output 'No shared-item code, extra network fields or test runner in candidate.'
}finally{$trial.Dispose();$base.Dispose()}
