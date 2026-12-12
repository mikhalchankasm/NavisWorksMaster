# Windows PowerShell -STA. Exercise the real command bar without opening Navisworks or a user model.
param([string]$AssemblyPath = (Join-Path $PSScriptRoot '..\..\NavisHelper.bundle\Contents\2027\NavisHelper.dll'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName WindowsBase,PresentationFramework,PresentationCore
$lib = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).Path)
$flags = [Reflection.BindingFlags]'Instance,Public,NonPublic'
function New-CommandBarTestInstance([string]$typename, [object[]]$values) {
  $type = $lib.GetType($typename, $true)
  $actualArgs=[object[]]::new($values.Length)
  for ($i=0; $i -lt $values.Length; $i++) {if($null -ne $values[$i]) { $actualArgs[$i]=$values[$i].psobject.BaseObject }}
  $ctor=$type.GetConstructors($flags) | Where-Object { $_.GetParameters().Length -eq $actualArgs.Length }
  $ctor.Invoke($actualArgs)
}
$mockfile = Join-Path $env:TEMP ('NhAudit-' + [guid]::NewGuid().ToString() + '.ini')
$settings = New-CommandBarTestInstance 'NavisHelper.Core.Localization.UiLanguageSettingsStore' @($mockfile)
$loc = New-CommandBarTestInstance 'NavisHelper.Core.Localization.UiLocalizationService' @($settings, [Globalization.CultureInfo]::GetCultureInfo('ru-RU'), $null)
$bindings = New-CommandBarTestInstance 'NavisHelper.WPF.PanelLocalizationBindings' @($loc, [Windows.Threading.Dispatcher]::CurrentDispatcher)
$row=[Windows.Controls.WrapPanel]::new()
$extras = [Collections.Generic.List[Windows.Controls.Button]]::new()
$all = [Collections.Generic.List[Windows.Controls.Button]]::new()
$makeIcon=$lib.GetType('NavisHelper.WPF.ViewIconButton').GetMethod('Create',[Reflection.BindingFlags]'Static,Public,NonPublic')
$kind=[Enum]::Parse($makeIcon.GetParameters()[6].ParameterType,"Neutral")
$script:testClicks=0
foreach ($id in 1..23) {
   $callback = if ($id -eq 23) { [Action]{$script:testClicks++} } else { [Action]{throw 'Wrong command'} }
   $b=$makeIcon.Invoke($null,@($bindings,'M10,16 V3 M4,9 L10,3 L16,9','Panel_Parent',$null,$callback,30.0,$kind))
   [Windows.Automation.AutomationProperties]::SetName($b, "item-$id")
   $all.Add($b)
   if ($id -le 15) { [void]$row.Children.Add($b) } else {$extras.Add($b)}
}
$change=[Action[bool]]{param($compact)}
$script:savedSize=48
$save=[Action[int]]{param($size) $script:savedSize=$size}
$bar= New-CommandBarTestInstance 'NavisHelper.WPF.PanelCommandBar' @($bindings,$row,$extras,$change,48,$save)
$type=$bar.GetType()
$element=$type.GetProperty("Element",$flags).GetValue($bar)
$setCompact=$type.GetMethod("SetCompact",$flags)
$sizeButton=$type.GetField('_sizes',$flags).GetValue($bar)
$toggle=$type.GetField('_mode',$flags).GetValue($bar)
$moreButton=$type.GetField('_more',$flags).GetValue($bar)
$setCompact.Invoke($bar,@($true))
if ($sizeButton.Content -ne '48') {throw 'Initial size was ignored'}
if (-not [Windows.Automation.AutomationProperties]::GetName($toggle)) {throw 'Missing mode label'}
foreach ($sizeIndex in 0..2) {
    $item=$sizeButton.ContextMenu.Items[$sizeIndex]
    $item.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.MenuItem]::ClickEvent,$item))
    if ($script:savedSize -ne $item.Tag) {throw 'Size change was not persisted'}
    $fits = 72 + 23 * [int]$item.Tag + 46
    foreach ($width in 140, 240, 400, 580, 850, 1150, 1250, 1600, ($fits-1), $fits, ($fits+1)) {
        $size=[Windows.Size]::new($width,56)
        foreach ($pass in 1..3) {
            $element.Measure($size)
            $element.Arrange([Windows.Rect]::new($size))
            $element.UpdateLayout()
        }
        $visible = @($all | Where-Object Visibility -eq 'Visible')
        $menu = @($moreButton.ContextMenu.Items | Where-Object Visibility -eq 'Visible')
        $names=@($menu | ForEach-Object { $_.Header } | Where-Object { $_ })
        $labels=@($visible | ForEach-Object {[Windows.Automation.AutomationProperties]::GetName($_)})+$names
        if (@($labels | Sort-Object -Unique).Count -ne 23) { throw 'Repeated commands' }
        if ($width -eq 140) {
           $target=$moreButton.ContextMenu.Items[22]
           $target.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.MenuItem]::ClickEvent,$target))
           [Windows.Threading.Dispatcher]::CurrentDispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::Background)
           $all[22].IsEnabled=$false
           $target.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.MenuItem]::ClickEvent,$target))
           [Windows.Threading.Dispatcher]::CurrentDispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::Background)
           if ($target.IsEnabled -or $script:testClicks -ne ($sizeIndex + 1)) {throw 'Unexpected overflow invocation'}
           $all[22].IsEnabled=$true
        }
        $offsets=@($visible | ForEach-Object { [Windows.Media.VisualTreeHelper]::GetOffset($_).Y } | Sort-Object -Unique)
        if (($visible.Count + $menu.Count -ne 23) -or $offsets.Count -gt 1 -or $row.DesiredSize.Height -gt 48 -or $names.Count -ne $menu.Count) {
            throw "Unexpected layout size=$($item.Tag) width=$width visible=$($visible.Count) menu=$($menu.Count) names=$($names.Count) h=$($row.DesiredSize.Height) rows=$($offsets.Count)"
        }
        if (($width -ge $fits) -ne ($visible.Count -eq 23)) {throw 'Incorrect overflow threshold'}
    }
}
$setCompact.Invoke($bar,@($false))
if (@($all | Where-Object Visibility -eq 'Visible').Count -ne 15) {throw 'Full toolbar did not restore'}
$setCompact.Invoke($bar,@($true))
if ($sizeButton.Content -ne '48') {throw 'Mode change lost button size'}
Write-Host 'Command bar passed 33 layouts and 3 overflow action checks.'
$bindings.Dispose()
