<#
Murmur desktop buddy prototype.
Native WPF only. In-memory state only: no persistence, sync, or network calls.
#>
[CmdletBinding()]
param(
    [ValidateRange(1, 65535)]
    [int]$Port = 4173,
    [int]$ServerPid = 0
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework
Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName WindowsBase

$script:serverProcess = $null
if ($ServerPid -gt 0) {
    try {
        $script:serverProcess = [System.Diagnostics.Process]::GetProcessById($ServerPid)
    } catch {
        exit 0
    }
}

$script:buddyPad = 8          # transparent room for the circle's soft shadow
$script:buddySize = 60
$script:windowSize = 76
$script:shadowPad = 12        # popup room for the bubble's soft shadow
$script:bubbleWidth = 276
$script:popupWidth = 300
$script:anchorGap = 16
$script:edgeGap = 24          # visible gap from the work-area edges at startup
$script:dashboardUrl = 'http://127.0.0.1:{0}/' -f $Port

$script:bubbleOpen = $false
$script:focusOnOpen = $false
$script:dragArmed = $false
$script:dragStart = $null
$script:suppressClick = $false
$script:reminderActive = $false
$script:closing = $false
$script:blinkTimer = $null
$script:serverTimer = $null
$script:hwndSource = $null
$script:hitTestHook = $null
$script:eyeLeft = $null
$script:eyeRight = $null

$buddyXaml = @'
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="Murmur buddy"
        Width="76" Height="76"
        WindowStyle="None" AllowsTransparency="True" Background="{x:Null}"
        ResizeMode="NoResize" ShowInTaskbar="False" Topmost="True"
        ShowActivated="False" WindowStartupLocation="Manual"
        UseLayoutRounding="True" SnapsToDevicePixels="True"
        FontFamily="Segoe UI">
  <Window.Resources>
    <Style x:Key="LinkButton" TargetType="Button">
      <Setter Property="Foreground" Value="#282621"/>
      <Setter Property="Background" Value="Transparent"/>
      <Setter Property="BorderThickness" Value="0"/>
      <Setter Property="FontFamily" Value="Segoe UI"/>
      <Setter Property="FontSize" Value="14"/>
      <Setter Property="FontWeight" Value="SemiBold"/>
      <Setter Property="Padding" Value="10,7"/>
      <Setter Property="Cursor" Value="Hand"/>
      <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="Button">
            <Grid>
              <Border x:Name="Bg" Background="{TemplateBinding Background}" CornerRadius="10" Padding="{TemplateBinding Padding}" SnapsToDevicePixels="True">
                <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" RecognizesAccessKey="False"/>
              </Border>
              <Border x:Name="FocusRing" Margin="-3" CornerRadius="13" BorderThickness="3" BorderBrush="#ff9972" Visibility="Collapsed" IsHitTestVisible="False"/>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True">
                <Setter TargetName="Bg" Property="Background" Value="#f0ede7"/>
              </Trigger>
              <Trigger Property="IsPressed" Value="True">
                <Setter TargetName="Bg" Property="Background" Value="#e6e2dc"/>
              </Trigger>
              <Trigger Property="IsKeyboardFocused" Value="True">
                <Setter TargetName="FocusRing" Property="Visibility" Value="Visible"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key="PrimaryButton" TargetType="Button">
      <Setter Property="Height" Value="44"/>
      <Setter Property="Foreground" Value="#ffffff"/>
      <Setter Property="Background" Value="#ba411e"/>
      <Setter Property="BorderThickness" Value="0"/>
      <Setter Property="FontFamily" Value="Segoe UI"/>
      <Setter Property="FontSize" Value="14"/>
      <Setter Property="FontWeight" Value="SemiBold"/>
      <Setter Property="Padding" Value="12,8"/>
      <Setter Property="Cursor" Value="Hand"/>
      <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="Button">
            <Grid>
              <Border x:Name="Bg" Background="{TemplateBinding Background}" CornerRadius="11" Padding="{TemplateBinding Padding}" SnapsToDevicePixels="True">
                <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" RecognizesAccessKey="False"/>
              </Border>
              <Border x:Name="FocusRing" Margin="-4" CornerRadius="14" BorderThickness="3" BorderBrush="#ff9972" Visibility="Collapsed" IsHitTestVisible="False"/>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True">
                <Setter TargetName="Bg" Property="Background" Value="#a83a1a"/>
              </Trigger>
              <Trigger Property="IsPressed" Value="True">
                <Setter TargetName="Bg" Property="Background" Value="#923015"/>
              </Trigger>
              <Trigger Property="IsKeyboardFocused" Value="True">
                <Setter TargetName="FocusRing" Property="Visibility" Value="Visible"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
  </Window.Resources>
  <Grid x:Name="Root" Background="{x:Null}">
    <Button x:Name="BuddyButton" Width="60" Height="60"
            HorizontalAlignment="Center" VerticalAlignment="Center"
            Background="{x:Null}" BorderThickness="0" Padding="0"
            Cursor="Hand" Focusable="True" FocusVisualStyle="{x:Null}"
            AutomationProperties.AutomationId="BuddyButton"
            AutomationProperties.Name="Murmur buddy"
            AutomationProperties.HelpText="Opens a gentle check-in.">
      <Button.Template>
        <ControlTemplate TargetType="Button">
          <Grid Width="60" Height="60" Background="{x:Null}">
            <Ellipse x:Name="BuddyCircle" Width="60" Height="60" Fill="#ef6036">
              <Ellipse.Effect>
                <DropShadowEffect BlurRadius="10" ShadowDepth="2" Direction="270" Opacity="0.25" Color="#2b1a12" RenderingBias="Quality"/>
              </Ellipse.Effect>
            </Ellipse>
            <Canvas Width="60" Height="60" Background="{x:Null}">
              <Ellipse x:Name="EyeLeft" Width="5" Height="8" Fill="#282621" Canvas.Left="20" Canvas.Top="24" RenderTransformOrigin="0.5,0.5"/>
              <Ellipse x:Name="EyeRight" Width="5" Height="8" Fill="#282621" Canvas.Left="35" Canvas.Top="24" RenderTransformOrigin="0.5,0.5"/>
            </Canvas>
            <Border x:Name="BuddyFocusRing" Margin="-6" CornerRadius="36" BorderThickness="3" BorderBrush="#ba411e" Visibility="Collapsed" IsHitTestVisible="False"/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsPressed" Value="True">
              <Setter TargetName="BuddyCircle" Property="Opacity" Value="0.9"/>
            </Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True">
              <Setter TargetName="BuddyFocusRing" Property="Visibility" Value="Visible"/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Button.Template>
    </Button>
    <Popup x:Name="BubblePopup" AllowsTransparency="True" StaysOpen="True" PopupAnimation="None" Focusable="False">
      <Grid x:Name="BubbleRoot" Width="300" Background="{x:Null}">
        <Border x:Name="BubbleShadow" Width="276" Margin="12" HorizontalAlignment="Center"
                Background="#faf9f6" BorderBrush="#e6e2dc" BorderThickness="1" CornerRadius="18" SnapsToDevicePixels="True">
          <Border.Effect>
            <DropShadowEffect BlurRadius="14" ShadowDepth="3" Direction="270" Opacity="0.16" Color="#392c1a" RenderingBias="Quality"/>
          </Border.Effect>
        </Border>
        <Border x:Name="BubbleCard" Width="276" Margin="12" HorizontalAlignment="Center" VerticalAlignment="Top"
                Background="#faf9f6" BorderBrush="#e6e2dc" BorderThickness="1" CornerRadius="18" Padding="18"
                SnapsToDevicePixels="True" TextOptions.TextFormattingMode="Display">
          <StackPanel>
            <TextBlock x:Name="GreetingText" FontFamily="Segoe UI" FontSize="18" FontWeight="SemiBold" Foreground="#282621" TextWrapping="Wrap"/>
            <TextBlock x:Name="BodyText" Margin="0,5,0,0" FontFamily="Segoe UI" FontSize="14" FontWeight="Normal" Foreground="#282621" TextWrapping="Wrap" LineHeight="20"/>
            <TextBlock x:Name="ReminderText" Margin="0,10,0,0" FontFamily="Segoe UI" FontSize="14" FontWeight="SemiBold" Foreground="#282621" TextWrapping="Wrap" LineHeight="20" Visibility="Collapsed" Text="A gentle reminder to take a breath."/>
            <Button x:Name="RemindButton" Margin="0,16,0,0" Style="{StaticResource PrimaryButton}" Content="Remind me in 1 minute" AutomationProperties.AutomationId="RemindButton" HorizontalAlignment="Stretch"/>
            <Grid Margin="0,8,0,0">
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width="Auto"/>
                <ColumnDefinition Width="*"/>
              </Grid.ColumnDefinitions>
              <Button x:Name="DashboardButton" Grid.Column="0" Style="{StaticResource LinkButton}" Content="Open dashboard" AutomationProperties.AutomationId="DashboardButton" HorizontalAlignment="Left"/>
              <Button x:Name="ExitButton" Grid.Column="1" Style="{StaticResource LinkButton}" Content="Exit buddy" AutomationProperties.AutomationId="ExitButton" HorizontalAlignment="Right"/>
            </Grid>
          </StackPanel>
        </Border>
      </Grid>
    </Popup>
  </Grid>
</Window>
'@

$script:window = [System.Windows.Markup.XamlReader]::Parse($buddyXaml)
$script:buddyButton = $script:window.FindName('BuddyButton')
$script:bubblePopup = $script:window.FindName('BubblePopup')
$script:bubbleRoot = $script:window.FindName('BubbleRoot')
$script:bubbleCard = $script:window.FindName('BubbleCard')
$script:greetingText = $script:window.FindName('GreetingText')
$script:bodyText = $script:window.FindName('BodyText')
$script:reminderText = $script:window.FindName('ReminderText')
$script:remindButton = $script:window.FindName('RemindButton')
$script:dashboardButton = $script:window.FindName('DashboardButton')
$script:exitButton = $script:window.FindName('ExitButton')

$script:bubblePopup.PlacementTarget = $script:window
$script:bubblePopup.Placement = [System.Windows.Controls.Primitives.PlacementMode]::Relative

function Limit-Value([double]$Value, [double]$Min, [double]$Max) {
    if ($Max -lt $Min) { return ($Min + $Max) / 2 }
    if ($Value -lt $Min) { return $Min }
    if ($Value -gt $Max) { return $Max }
    return $Value
}

function Set-InitialBuddyPosition {
    # Circle bounds are inset 8 DIP inside the transparent window.
    $work = [System.Windows.SystemParameters]::WorkArea
    $script:window.Left = $work.Right - $script:edgeGap - $script:buddyPad - $script:buddySize
    $script:window.Top = $work.Bottom - $script:edgeGap - $script:buddyPad - $script:buddySize
}

function Limit-BuddyToWorkArea {
    $work = [System.Windows.SystemParameters]::WorkArea
    $script:window.Left = Limit-Value $script:window.Left $work.Left ($work.Right - $script:windowSize)
    $script:window.Top = Limit-Value $script:window.Top $work.Top ($work.Bottom - $script:windowSize)
}

function Set-CheckInCopy {
    $hour = (Get-Date).Hour
    if ($hour -ge 5 -and $hour -lt 12) {
        $greeting = 'Good morning.'
        $body = 'One small step is enough.'
    } elseif ($hour -ge 12 -and $hour -lt 17) {
        $greeting = 'Good afternoon.'
        $body = 'A little pause is always okay.'
    } else {
        $greeting = 'Time to unwind.'
        $body = "It's okay to call it a day."
    }
    $script:greetingText.Text = $greeting
    $script:bodyText.Text = $body
}

function Update-BubblePosition {
    $work = [System.Windows.SystemParameters]::WorkArea
    $pad = $script:shadowPad
    $bubbleWidth = $script:bubbleWidth
    $buddyRadius = $script:buddySize / 2
    $gap = $script:anchorGap

    # Invalidate the short content chain so measuring before the popup opens is accurate.
    $script:reminderText.InvalidateMeasure()
    $script:bubbleCard.Child.InvalidateMeasure()
    $script:bubbleCard.InvalidateMeasure()
    $script:bubbleRoot.InvalidateMeasure()
    $script:bubbleRoot.Measure([System.Windows.Size]::new($script:popupWidth, [double]::PositiveInfinity))
    $popupHeight = [Math]::Ceiling($script:bubbleRoot.DesiredSize.Height)
    if ($popupHeight -lt 80) { $popupHeight = 212 }  # safe fallback before first layout
    $cardHeight = $popupHeight - (2 * $pad)

    $centerX = $script:window.Left + ($script:windowSize / 2)
    $centerY = $script:window.Top + ($script:windowSize / 2)

    # Keep the popup (bubble plus its shadow padding) inside the work area.
    $leftLimit = $work.Left + $pad
    $rightLimit = $work.Right - $pad - $bubbleWidth
    $bubbleLeft = Limit-Value ($centerX - ($bubbleWidth / 2)) $leftLimit $rightLimit

    $topLimit = $work.Top + $pad
    $bottomLimit = $work.Bottom - $pad
    $aboveTop = $centerY - $buddyRadius - $gap - $cardHeight
    $belowTop = $centerY + $buddyRadius + $gap
    if ($aboveTop -ge $topLimit) {
        $bubbleTop = $aboveTop
    } elseif (($belowTop + $cardHeight) -le $bottomLimit) {
        $bubbleTop = $belowTop
    } elseif (($centerY - $topLimit) -ge ($bottomLimit - $centerY)) {
        $bubbleTop = $aboveTop
    } else {
        $bubbleTop = $belowTop
    }
    $bubbleTop = Limit-Value $bubbleTop $topLimit ($bottomLimit - $cardHeight)

    $script:bubblePopup.HorizontalOffset = $bubbleLeft - $pad - $script:window.Left
    $script:bubblePopup.VerticalOffset = $bubbleTop - $pad - $script:window.Top
}

function Focus-RemindButton {
    $script:window.Dispatcher.BeginInvoke([Action]{
        if ($script:bubbleOpen -and $script:window.IsActive) {
            $script:remindButton.Focus() | Out-Null
        }
    }, [System.Windows.Threading.DispatcherPriority]::Input) | Out-Null
}

function Show-Bubble([bool]$FocusContent) {
    if ($script:bubbleOpen) {
        Update-BubblePosition
        if ($FocusContent) { Focus-RemindButton }
        return
    }
    Set-CheckInCopy
    $script:focusOnOpen = $FocusContent
    $script:bubbleOpen = $true
    Update-BubblePosition
    $script:bubblePopup.IsOpen = $true
    Update-BubblePosition
}

function Hide-Bubble([switch]$ReturnFocus) {
    if (-not $script:bubbleOpen) { return }
    $script:bubbleOpen = $false
    $script:focusOnOpen = $false
    $script:bubblePopup.IsOpen = $false
    $script:reminderText.Visibility = [System.Windows.Visibility]::Collapsed
    if ($ReturnFocus -and -not $script:closing) {
        $script:buddyButton.Focus() | Out-Null
    }
}

function Toggle-Bubble {
    if ($script:bubbleOpen) {
        Hide-Bubble
    } else {
        Show-Bubble $true
    }
}

function Start-ServerWatch {
    if ($null -eq $script:serverProcess) { return }
    $script:serverTimer = New-Object System.Windows.Threading.DispatcherTimer
    $script:serverTimer.Interval = [TimeSpan]::FromMilliseconds(700)
    $script:serverTimer.Add_Tick({
        $alive = $true
        try {
            if ($script:serverProcess.HasExited) { $alive = $false }
        } catch {
            $alive = $false
        }
        if (-not $alive) {
            $script:serverTimer.Stop()
            $script:window.Close()
        }
    })
    $script:serverTimer.Start()
}

function Start-Blink {
    if (-not [System.Windows.SystemParameters]::ClientAreaAnimation) { return }
    $script:blinkTimer = New-Object System.Windows.Threading.DispatcherTimer
    $script:blinkTimer.Interval = [TimeSpan]::FromMilliseconds((Get-Random -Minimum 2800 -Maximum 5600))
    $script:blinkTimer.Add_Tick({
        $script:blinkTimer.Stop()
        try {
            # Respect the Windows "Show animations in Windows" setting live.
            if ([System.Windows.SystemParameters]::ClientAreaAnimation) {
                foreach ($eye in @($script:eyeLeft, $script:eyeRight)) {
                    if ($null -eq $eye) { continue }
                    $ease = New-Object System.Windows.Media.Animation.QuadraticEase
                    $ease.EasingMode = [System.Windows.Media.Animation.EasingMode]::EaseInOut
                    $blink = New-Object System.Windows.Media.Animation.DoubleAnimation
                    $blink.From = 1.0
                    $blink.To = 0.12
                    $blink.Duration = [System.Windows.Duration]([TimeSpan]::FromMilliseconds(95))
                    $blink.AutoReverse = $true
                    $blink.EasingFunction = $ease
                    $eye.RenderTransform.BeginAnimation([System.Windows.Media.ScaleTransform]::ScaleYProperty, $blink)
                }
            }
        } finally {
            if (-not $script:closing) {
                $script:blinkTimer.Interval = [TimeSpan]::FromMilliseconds((Get-Random -Minimum 2800 -Maximum 5600))
                $script:blinkTimer.Start()
            }
        }
    })
    $script:blinkTimer.Start()
}

# Only the 60 DIP circle accepts mouse input; shadow, focus ring, and padding pass through.
$script:window.Add_SourceInitialized({
    $helper = New-Object System.Windows.Interop.WindowInteropHelper($script:window)
    $script:hwndSource = [System.Windows.Interop.HwndSource]::FromHwnd($helper.Handle)
    $script:hitTestHook = [System.Windows.Interop.HwndSourceHook]{
        param([IntPtr]$hWnd, [int]$msg, [IntPtr]$wParam, [IntPtr]$lParam, [ref]$handled)
        if ($msg -ne 0x0084) { return [IntPtr]::Zero }
        try {
            $value = $lParam.ToInt64()
            $x = $value -band 0xFFFF
            if ($x -ge 0x8000) { $x -= 0x10000 }
            $y = ($value -shr 16) -band 0xFFFF
            if ($y -ge 0x8000) { $y -= 0x10000 }
            $local = $script:window.PointFromScreen((New-Object System.Windows.Point($x, $y)))
            $dx = $local.X - ($script:windowSize / 2)
            $dy = $local.Y - ($script:windowSize / 2)
            $radius = $script:buddySize / 2
            $handled.Value = $true
            if (($dx * $dx + $dy * $dy) -le ($radius * $radius)) {
                return [IntPtr]1       # HTCLIENT
            }
            return [IntPtr](-1)        # HTTRANSPARENT
        } catch {
            return [IntPtr]::Zero
        }
    }
    $script:hwndSource.AddHook($script:hitTestHook)
})

$script:window.Add_Loaded({
    $script:buddyButton.ApplyTemplate()
    $script:eyeLeft = $script:buddyButton.Template.FindName('EyeLeft', $script:buddyButton)
    $script:eyeRight = $script:buddyButton.Template.FindName('EyeRight', $script:buddyButton)
    # Template resources can be frozen; use fresh mutable transforms for blink animations.
    foreach ($eye in @($script:eyeLeft, $script:eyeRight)) {
        if ($null -ne $eye) {
            $eye.RenderTransform = New-Object System.Windows.Media.ScaleTransform(1.0, 1.0)
        }
    }
    Start-ServerWatch
    Start-Blink
})

$script:window.Add_Closed({
    $script:closing = $true
    if ($null -ne $script:serverTimer) { $script:serverTimer.Stop() }
    if ($null -ne $script:blinkTimer) { $script:blinkTimer.Stop() }
    if ($null -ne $script:reminderTimer) { $script:reminderTimer.Stop() }
    $script:bubbleOpen = $false
    if ($null -ne $script:bubblePopup) { $script:bubblePopup.IsOpen = $false }
    if ($null -ne $script:hwndSource -and $null -ne $script:hitTestHook) {
        $script:hwndSource.RemoveHook($script:hitTestHook)
    }
})

$script:window.Add_LocationChanged({
    if ($script:bubbleOpen) { Update-BubblePosition }
})

$script:window.Add_Deactivated({
    if ($script:bubbleOpen) { Hide-Bubble }
})

$script:window.Add_PreviewKeyDown({
    param($sender, $e)
    if (-not $script:bubbleOpen) { return }
    if ($e.Key -eq [System.Windows.Input.Key]::Escape) {
        Hide-Bubble -ReturnFocus
        $e.Handled = $true
    } elseif ($e.Key -eq [System.Windows.Input.Key]::Tab -and -not $script:bubbleRoot.IsKeyboardFocusWithin) {
        $script:remindButton.Focus() | Out-Null
        $e.Handled = $true
    }
})

# Buddy: keyboard/mouse click toggles; movement past the Windows drag threshold drags.
$script:buddyButton.Add_PreviewMouseLeftButtonDown({
    param($sender, $e)
    if ($e.ChangedButton -eq [System.Windows.Input.MouseButton]::Left) {
        $script:dragArmed = $true
        $script:dragStart = $e.GetPosition($script:buddyButton)
        $script:suppressClick = $false
    }
})

$script:buddyButton.Add_PreviewMouseMove({
    param($sender, $e)
    if (-not $script:dragArmed) { return }
    if ($e.LeftButton -ne [System.Windows.Input.MouseButtonState]::Pressed) {
        $script:dragArmed = $false
        return
    }
    $point = $e.GetPosition($script:buddyButton)
    $dx = [Math]::Abs($point.X - $script:dragStart.X)
    $dy = [Math]::Abs($point.Y - $script:dragStart.Y)
    $thresholdX = [System.Windows.SystemParameters]::MinimumHorizontalDragDistance
    $thresholdY = [System.Windows.SystemParameters]::MinimumVerticalDragDistance
    if ($dx -ge $thresholdX -or $dy -ge $thresholdY) {
        $script:dragArmed = $false
        $script:suppressClick = $true
        try {
            $script:buddyButton.ReleaseMouseCapture()
            $script:window.DragMove()
        } catch {
            # The button can be released between the move event and DragMove.
        }
        Limit-BuddyToWorkArea
        if ($script:bubbleOpen) { Update-BubblePosition }
        $script:window.Dispatcher.BeginInvoke([Action]{
            $script:suppressClick = $false
        }, [System.Windows.Threading.DispatcherPriority]::ApplicationIdle) | Out-Null
    }
})

$script:buddyButton.Add_PreviewMouseLeftButtonUp({
    $script:dragArmed = $false
})

$script:buddyButton.Add_LostMouseCapture({
    $script:dragArmed = $false
})

$script:buddyButton.Add_Click({
    if ($script:suppressClick) {
        $script:suppressClick = $false
        return
    }
    Toggle-Bubble
})

# Bubble controls.
$script:bubbleRoot.Add_PreviewKeyDown({
    param($sender, $e)
    if ($e.Key -eq [System.Windows.Input.Key]::Escape) {
        Hide-Bubble -ReturnFocus
        $e.Handled = $true
        return
    }
    if ($e.Key -eq [System.Windows.Input.Key]::Tab) {
        $buttons = @($script:remindButton, $script:dashboardButton, $script:exitButton)
        $focused = [System.Windows.Input.Keyboard]::FocusedElement
        $index = -1
        for ($i = 0; $i -lt $buttons.Count; $i++) {
            if ([object]::ReferenceEquals($buttons[$i], $focused)) { $index = $i; break }
        }
        $backward = $e.KeyboardDevice.Modifiers.HasFlag([System.Windows.Input.ModifierKeys]::Shift)
        if ($backward) {
            if ($index -lt 0) { $index = 0 }
            $next = ($index - 1 + $buttons.Count) % $buttons.Count
        } else {
            $next = ($index + 1) % $buttons.Count
        }
        $buttons[$next].Focus() | Out-Null
        $e.Handled = $true
    }
})

$script:bubblePopup.Add_Opened({
    if ($script:focusOnOpen) {
        $script:focusOnOpen = $false
        Focus-RemindButton
    }
})

$script:remindButton.Add_Click({
    if ($script:reminderActive) {
        $script:reminderTimer.Stop()
        $script:reminderActive = $false
        $script:remindButton.Content = 'Remind me in 1 minute'
    } else {
        $script:reminderTimer.Stop()
        $script:reminderActive = $true
        $script:reminderText.Visibility = [System.Windows.Visibility]::Collapsed
        $script:remindButton.Content = 'Reminder set - Cancel'
        $script:reminderTimer.Start()
    }
    if ($script:bubbleOpen) { Update-BubblePosition }
})

$script:reminderTimer = New-Object System.Windows.Threading.DispatcherTimer
$script:reminderTimer.Interval = [TimeSpan]::FromMinutes(1)
$script:reminderTimer.Add_Tick({
    $script:reminderTimer.Stop()
    $script:reminderActive = $false
    $script:remindButton.Content = 'Remind me in 1 minute'
    $script:reminderText.Visibility = [System.Windows.Visibility]::Visible
    if ($script:bubbleOpen) {
        Update-BubblePosition
    } else {
        # Quietly surface the reminder; focus moves only if this window is already active.
        Show-Bubble ([bool]$script:window.IsActive)
    }
})

$script:dashboardButton.Add_Click({
    Hide-Bubble
    try {
        Start-Process -FilePath $script:dashboardUrl
    } catch {
        # Opening the default browser is best-effort; report it and keep the buddy usable.
        $message = 'Murmur buddy: could not open the dashboard at {0}: {1}' -f $script:dashboardUrl, $_.Exception.Message
        [Console]::Error.WriteLine($message)
    }
})

$script:exitButton.Add_Click({
    $script:window.Close()
})

Set-InitialBuddyPosition
Set-CheckInCopy

$app = New-Object System.Windows.Application
$app.ShutdownMode = [System.Windows.ShutdownMode]::OnMainWindowClose
[void]$app.Run($script:window)
