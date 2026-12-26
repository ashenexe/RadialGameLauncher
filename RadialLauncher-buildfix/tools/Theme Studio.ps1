# Radial Launcher - Theme Studio
# Customise the wheel's geometry, colours, animation, typography and sounds.
# Saves to Documents\Game Groups\theme.json (restart the wheel to apply).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

$groupsRoot = Join-Path $env:USERPROFILE 'Documents\Game Groups'
if (-not (Test-Path $groupsRoot)) { New-Item -ItemType Directory -Force -Path $groupsRoot | Out-Null }
$themeFile = Join-Path $groupsRoot 'theme.json'

# defaults (match the app's built-in values)
$cfg = @{
    centerRadius = 82; innerGap = 10; slicePad = 1.6; tileSize = 50
    animSpeed = 1.0; openEase = 3.0; fontScale = 1.0; dimAlpha = 0.48
    fontFamily = 'Segoe UI'; accent = ''; adaptive = $true; sounds = $true
    openSound = ''; diceSound = ''
}
if (Test-Path $themeFile) {
    try {
        $t = Get-Content $themeFile -Raw | ConvertFrom-Json
        foreach ($k in @('centerRadius','innerGap','slicePad','tileSize','animSpeed','openEase','fontScale','dimAlpha')) {
            if ($t.PSObject.Properties[$k]) { $cfg[$k] = [double]$t.$k }
        }
        foreach ($k in @('fontFamily','accent','openSound','diceSound')) {
            if ($t.PSObject.Properties[$k] -and $t.$k) { $cfg[$k] = [string]$t.$k }
        }
        if ($t.PSObject.Properties['adaptive']) { $cfg['adaptive'] = [bool]$t.adaptive }
        if ($t.PSObject.Properties['sounds'])   { $cfg['sounds']   = [bool]$t.sounds }
    } catch {}
}

$form = New-Object Windows.Forms.Form
$form.Text = 'Radial Launcher - Theme Studio'
$form.Size = New-Object Drawing.Size(600, 810)
$form.StartPosition = 'CenterScreen'
$form.MaximizeBox = $false
$form.Font = New-Object Drawing.Font('Segoe UI', 9)

$fontOptions = @('Segoe UI','Segoe UI Semibold','Arial','Trebuchet MS','Verdana','Consolas','Georgia','Candara','Franklin Gothic Medium')

function Make-Slider([string]$text, [double]$min, [double]$max, [string]$key, [int]$tick, [int]$y) {
    $lbl = New-Object Windows.Forms.Label
    $lbl.Text = $text
    $lbl.Size = New-Object Drawing.Size(430, 16); $lbl.Location = New-Object Drawing.Point(20, $y)
    $form.Controls.Add($lbl)

    $val = New-Object Windows.Forms.Label
    $val.Size = New-Object Drawing.Size(70, 16); $val.Location = New-Object Drawing.Point(460, ($y + 1))
    $val.Text = ([double]$cfg[$key]).ToString('0.##')
    $form.Controls.Add($val)

    $sl = New-Object Windows.Forms.TrackBar
    $sl.Minimum = [int]($min * $tick); $sl.Maximum = [int]($max * $tick)
    $sl.Value = [Math]::Max($sl.Minimum, [Math]::Min($sl.Maximum, [int][Math]::Round([double]$cfg[$key] * $tick)))
    $sl.SmallChange = $tick; $sl.LargeChange = $tick * 4
    $sl.Size = New-Object Drawing.Size(500, 34); $sl.Location = New-Object Drawing.Point(20, ($y + 16))
    $form.Controls.Add($sl)
    $sl.Add_ValueChanged({ param($s, $e)
        $v = $s.Value / $tick
        $val.Text = $v.ToString('0.##')
        $script:_current[$key] = $v
    }.GetNewClosure())
    return $sl
}

$script:_current = $cfg

$y = 15
[void](Make-Slider 'Centre circle radius' 60 120 'centerRadius' 1 $y);        $y += 52
[void](Make-Slider 'Gap between centre and ring' 0 44 'innerGap' 1 $y);       $y += 52
[void](Make-Slider 'Slice spacing (degrees)' 0 8 'slicePad' 1 $y);            $y += 52
[void](Make-Slider 'Tile size' 34 72 'tileSize' 1 $y);                        $y += 52
$y += 12

$lblAnim = New-Object Windows.Forms.Label
$lblAnim.Text = 'Animation'
$lblAnim.Font = New-Object Drawing.Font('Segoe UI', 10, [Drawing.FontStyle]::Bold)
$lblAnim.Size = New-Object Drawing.Size(200, 18); $lblAnim.Location = New-Object Drawing.Point(20, $y)
$form.Controls.Add($lblAnim); $y += 22

[void](Make-Slider 'Animation speed' 0.4 3 'animSpeed' 2 $y);                 $y += 52
[void](Make-Slider 'Open easing (snap < 3, floaty < 1.5)' 1 6 'openEase' 2 $y); $y += 52
[void](Make-Slider 'Dim behind the wheel' 0 1 'dimAlpha' 4 $y);               $y += 52

$lblStyle = New-Object Windows.Forms.Label
$lblStyle.Text = 'Style'
$lblStyle.Font = New-Object Drawing.Font('Segoe UI', 10, [Drawing.FontStyle]::Bold)
$lblStyle.Size = New-Object Drawing.Size(200, 18); $lblStyle.Location = New-Object Drawing.Point(20, $y)
$form.Controls.Add($lblStyle); $y += 22

[void](Make-Slider 'Text scale' 0.75 1.6 'fontScale' 4 $y);                   $y += 52

# font family
$lblFont = New-Object Windows.Forms.Label
$lblFont.Text = 'Font family'
$lblFont.Size = New-Object Drawing.Size(120, 18); $lblFont.Location = New-Object Drawing.Point(20, $y)
$form.Controls.Add($lblFont)

$cmbFont = New-Object Windows.Forms.ComboBox
$cmbFont.DropDownStyle = 'DropDownList'
foreach ($f in $fontOptions) { [void]$cmbFont.Items.Add($f) }
$cmbFont.Size = New-Object Drawing.Size(220, 22); $cmbFont.Location = New-Object Drawing.Point(150, ($y - 3))
if ($fontOptions -contains $cfg['fontFamily']) { $cmbFont.SelectedItem = $cfg['fontFamily'] }
else { $cmbFont.SelectedItem = 'Segoe UI' }
$form.Controls.Add($cmbFont)
$y += 32

# accent colour override
$lblAcc = New-Object Windows.Forms.Label
$lblAcc.Text = 'Accent colour (empty = auto)'
$lblAcc.Size = New-Object Drawing.Size(430, 18); $lblAcc.Location = New-Object Drawing.Point(20, $y)
$form.Controls.Add($lblAcc)

$btnAcc = New-Object Windows.Forms.Button
$btnAcc.Text = if ($cfg['accent']) { 'Accent: ' + $cfg['accent'] } else { 'Accent: auto' }
$btnAcc.Size = New-Object Drawing.Size(200, 26); $btnAcc.Location = New-Object Drawing.Point(20, ($y + 18))
$form.Controls.Add($btnAcc)
$btnAcc.Add_Click({
    $cd = New-Object Windows.Forms.ColorDialog
    if ($cd.ShowDialog($form) -eq [Windows.Forms.DialogResult]::OK) {
        $script:_current['accent'] = ('#{0:X2}{1:X2}{2:X2}' -f $cd.Color.R, $cd.Color.G, $cd.Color.B)
        $btnAcc.Text = 'Accent: ' + $script:_current['accent']
    }
})

$btnAccReset = New-Object Windows.Forms.Button
$btnAccReset.Text = 'Reset to auto'
$btnAccReset.Size = New-Object Drawing.Size(110, 26); $btnAccReset.Location = New-Object Drawing.Point(230, ($y + 18))
$form.Controls.Add($btnAccReset)
$btnAccReset.Add_Click({
    $script:_current['accent'] = ''
    $btnAcc.Text = 'Accent: auto'
})
$y += 54

# adaptive artwork colours
$chkAdaptive = New-Object Windows.Forms.CheckBox
$chkAdaptive.Text = 'Adaptive atmosphere - the wheel recolours from the hovered game''s artwork'
$chkAdaptive.Size = New-Object Drawing.Size(500, 18); $chkAdaptive.Location = New-Object Drawing.Point(20, $y)
$chkAdaptive.Checked = [bool]$cfg['adaptive']
$form.Controls.Add($chkAdaptive)
$y += 26

# sounds
$chkSounds = New-Object Windows.Forms.CheckBox
$chkSounds.Text = 'Sounds enabled'
$chkSounds.Size = New-Object Drawing.Size(200, 18); $chkSounds.Location = New-Object Drawing.Point(20, $y)
$chkSounds.Checked = [bool]$cfg['sounds']
$form.Controls.Add($chkSounds)

$btnOpen = New-Object Windows.Forms.Button
$btnOpen.Text = if ($cfg['openSound']) { 'Open sound: set' } else { 'Open sound...' }
$btnOpen.Size = New-Object Drawing.Size(150, 24); $btnOpen.Location = New-Object Drawing.Point(230, ($y - 2))
$form.Controls.Add($btnOpen)
$btnOpen.Add_Click({
    $fd = New-Object Windows.Forms.OpenFileDialog
    $fd.Filter = 'WAV sounds|*.wav'
    if ($fd.ShowDialog($form) -eq [Windows.Forms.DialogResult]::OK) {
        $script:_current['openSound'] = $fd.FileName
        $btnOpen.Text = 'Open sound: set'
    }
})

$btnDice = New-Object Windows.Forms.Button
$btnDice.Text = if ($cfg['diceSound']) { 'Dice sound: set' } else { 'Dice sound...' }
$btnDice.Size = New-Object Drawing.Size(150, 24); $btnDice.Location = New-Object Drawing.Point(390, ($y - 2))
$form.Controls.Add($btnDice)
$btnDice.Add_Click({
    $fd = New-Object Windows.Forms.OpenFileDialog
    $fd.Filter = 'WAV sounds|*.wav'
    if ($fd.ShowDialog($form) -eq [Windows.Forms.DialogResult]::OK) {
        $script:_current['diceSound'] = $fd.FileName
        $btnDice.Text = 'Dice sound: set'
    }
})
$y += 36

# save / reset buttons
$btnSave = New-Object Windows.Forms.Button
$btnSave.Text = 'Save theme'
$btnSave.Size = New-Object Drawing.Size(140, 32); $btnSave.Location = New-Object Drawing.Point(20, $y)
$form.Controls.Add($btnSave)

$btnReset = New-Object Windows.Forms.Button
$btnReset.Text = 'Reset to defaults'
$btnReset.Size = New-Object Drawing.Size(140, 32); $btnReset.Location = New-Object Drawing.Point(170, $y)
$form.Controls.Add($btnReset)

$lblHint = New-Object Windows.Forms.Label
$lblHint.Text = "Saves to $themeFile`nRestart the wheel (open it again) to apply."
$lblHint.Size = New-Object Drawing.Size(500, 40); $lblHint.Location = New-Object Drawing.Point(20, ($y + 40))
$form.Controls.Add($lblHint)

$btnSave.Add_Click({
    $cfg = $script:_current
    $cfg['fontFamily'] = $cmbFont.SelectedItem
    $cfg['adaptive'] = $chkAdaptive.Checked
    $cfg['sounds'] = $chkSounds.Checked
    $o = [ordered]@{
        centerRadius = [double]$cfg['centerRadius']; innerGap = [double]$cfg['innerGap']
        slicePad = [double]$cfg['slicePad']; tileSize = [double]$cfg['tileSize']
        animSpeed = [double]$cfg['animSpeed']; openEase = [double]$cfg['openEase']
        fontScale = [double]$cfg['fontScale']; dimAlpha = [double]$cfg['dimAlpha']
        fontFamily = [string]$cfg['fontFamily']; accent = [string]$cfg['accent']
        adaptive = [bool]$cfg['adaptive']; sounds = [bool]$cfg['sounds']
        openSound = [string]$cfg['openSound']; diceSound = [string]$cfg['diceSound']
    }
    try {
        $o | ConvertTo-Json | Set-Content -Encoding UTF8 $themeFile
        [Windows.Forms.MessageBox]::Show(
            "Theme saved!`n`nRestart the wheel to apply.", 'Theme Studio',
            'OK', 'Information') | Out-Null
    } catch {
        [Windows.Forms.MessageBox]::Show($_.Exception.Message, 'Save failed', 'OK', 'Error') | Out-Null
    }
})

$btnReset.Add_Click({
    if (Test-Path $themeFile) {
        Remove-Item $themeFile -Force
        [Windows.Forms.MessageBox]::Show(
            "Theme reset to defaults.`n`nRestart the wheel to apply.", 'Theme Studio',
            'OK', 'Information') | Out-Null
    }
})

[void]$form.ShowDialog()
