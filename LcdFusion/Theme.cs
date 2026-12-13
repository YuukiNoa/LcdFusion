using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Shell;

namespace LcdFusion
{
    // Centralised Mica Dark + borderless ghost controls design system applied to the whole window.
    internal static class Theme
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWA_CAPTION_COLOR = 35;
        private const int DWMWA_TEXT_COLOR = 36;
        private const int DWMWCP_ROUND = 2;

        // Win32 COLORREF is 0x00BBGGRR
        private const int CaptionBgColorRef = 0x00120D0B;   // #0B0D12
        private const int CaptionTextColorRef = 0x00F8F0EC; // #ECF0F8
        private const int BorderColorRef = 0x00241D18;      // subtle dark border

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [ThreadStatic]
        private static ResourceDictionary _shared;

        /// <summary>
        /// Thread-local cached and frozen ResourceDictionary parsed once per UI/STA thread.
        /// Eliminates repeated XamlReader.Parse overhead across MainWindow, SettingsWindow, AboutDialog, and TrayMenuWindow.
        /// </summary>
        public static ResourceDictionary Shared
        {
            get
            {
                ResourceDictionary dict = _shared;
                if (dict == null)
                {
                    dict = ParseAndFreeze();
                    _shared = dict;
                }
                return dict;
            }
        }

        public static ResourceDictionary Build()
        {
            return Shared;
        }

        private static ResourceDictionary ParseAndFreeze()
        {
            var dict = (ResourceDictionary)XamlReader.Parse(Xaml);
            foreach (object key in dict.Keys)
            {
                var freezable = dict[key] as Freezable;
                if (freezable != null && freezable.CanFreeze && !freezable.IsFrozen)
                    freezable.Freeze();
            }
            return dict;
        }

        public static void ApplyDarkTitleBar(Window window)
        {
            if (window == null) return;
            Action apply = () => ApplyDarkTitleBarNow(window);
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero)
            {
                apply();
                return;
            }
            window.SourceInitialized += delegate { apply(); };
        }

        public static void ApplyCustomChrome(Window window)
        {
            if (window == null) return;
            var chrome = new WindowChrome
            {
                CaptionHeight = 44,
                ResizeBorderThickness = new Thickness(6),
                GlassFrameThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false
            };
            WindowChrome.SetWindowChrome(window, chrome);
            ApplyDarkTitleBar(window);
        }

        private static void ApplyDarkTitleBarNow(Window window)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;

                int dark = 1;
                if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int)) != 0)
                    DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref dark, sizeof(int));

                int corner = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

                int border = BorderColorRef;
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));

                int caption = CaptionBgColorRef;
                DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));

                int text = CaptionTextColorRef;
                DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref text, sizeof(int));
            }
            catch { }
        }

        private const string Xaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
                    xmlns:sys='clr-namespace:System;assembly=mscorlib'>

  <!-- Mica Dark Design Tokens -->
  <SolidColorBrush x:Key='Bg' Color='#0B0D12'/>
  <RadialGradientBrush x:Key='WindowGlowBrush' GradientOrigin='0.20,0.00' Center='0.20,0.00' RadiusX='0.85' RadiusY='0.58'>
    <GradientStop Color='#125E8BFF' Offset='0.0'/>
    <GradientStop Color='#000B0D12' Offset='1.0'/>
  </RadialGradientBrush>

  <SolidColorBrush x:Key='CardBg' Color='#9E161B26'/>
  <SolidColorBrush x:Key='CardHoverBg' Color='#BD1A202D'/>
  <SolidColorBrush x:Key='CardActiveBg' Color='#D91C2436'/>
  <SolidColorBrush x:Key='DrawerBg' Color='#F50F131C'/>
  <SolidColorBrush x:Key='BezelBg' Color='#05070B'/>
  <SolidColorBrush x:Key='BezelBorder' Color='#1B2232'/>

  <SolidColorBrush x:Key='Surface' Color='#141925'/>
  <SolidColorBrush x:Key='Surface2' Color='#1B2233'/>
  <SolidColorBrush x:Key='Panel' Color='#0E121B'/>
  <SolidColorBrush x:Key='Border' Color='#242E44'/>
  <SolidColorBrush x:Key='BorderSoft' Color='#12FFFFFF'/>
  <SolidColorBrush x:Key='BorderHover' Color='#20FFFFFF'/>
  <SolidColorBrush x:Key='AccentBorder' Color='#8C5E8BFF'/>

  <SolidColorBrush x:Key='Text' Color='#ECF0F8'/>
  <SolidColorBrush x:Key='Subtle' Color='#94A3B8'/>
  <SolidColorBrush x:Key='Muted' Color='#738096'/>
  <SolidColorBrush x:Key='Accent' Color='#5E8BFF'/>
  <SolidColorBrush x:Key='AccentHover' Color='#7BA0FF'/>
  <SolidColorBrush x:Key='AccentSoft' Color='#245E8BFF'/>
  <SolidColorBrush x:Key='AccentSoftHover' Color='#385E8BFF'/>
  <SolidColorBrush x:Key='AccentLightText' Color='#8AB0FF'/>
  <SolidColorBrush x:Key='AccentText' Color='#0A0E18'/>

  <SolidColorBrush x:Key='Hover' Color='#14FFFFFF'/>
  <SolidColorBrush x:Key='Pressed' Color='#1FFFFFFF'/>
  <SolidColorBrush x:Key='LedOn' Color='#34D399'/>
  <SolidColorBrush x:Key='LedOff' Color='#EF4444'/>
  <SolidColorBrush x:Key='Green' Color='#34D399'/>
  <SolidColorBrush x:Key='Red' Color='#EF4444'/>

  <!-- Borderless Ghost Icon Button -->
  <Style x:Key='GhostIconBtn' TargetType='Button'>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='BorderBrush' Value='Transparent'/>
    <Setter Property='BorderThickness' Value='0'/>
    <Setter Property='Foreground' Value='{StaticResource Muted}'/>
    <Setter Property='HorizontalContentAlignment' Value='Center'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Padding' Value='0'/>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='bd' CornerRadius='8' Background='{TemplateBinding Background}'
                  Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center'
                              TextElement.Foreground='{TemplateBinding Foreground}'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='#14FFFFFF'/>
              <Setter Property='Foreground' Value='#F8FAFC'/>
            </Trigger>
            <Trigger Property='IsPressed' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='#1FFFFFFF'/>
              <Setter Property='Foreground' Value='#FFFFFF'/>
            </Trigger>
            <Trigger Property='IsEnabled' Value='False'>
              <Setter TargetName='bd' Property='Opacity' Value='0.35'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- Active / Toggled Ghost Button (Circle Mask, Fit/Fill, ScreenOff Pill) -->
  <Style x:Key='GhostToggleBtn' TargetType='Button' BasedOn='{StaticResource GhostIconBtn}'>
    <Setter Property='Background' Value='{StaticResource AccentSoft}'/>
    <Setter Property='Foreground' Value='{StaticResource AccentLightText}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='bd' CornerRadius='8' Background='{TemplateBinding Background}'
                  Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'
                              TextElement.Foreground='{TemplateBinding Foreground}'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='{StaticResource AccentSoftHover}'/>
              <Setter Property='Foreground' Value='#B4CCFF'/>
            </Trigger>
            <Trigger Property='IsPressed' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='#455E8BFF'/>
            </Trigger>
            <Trigger Property='IsEnabled' Value='False'>
              <Setter TargetName='bd' Property='Opacity' Value='0.35'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- LED Dot Button Hit Target (28x28 transparent, soft hover) -->
  <Style x:Key='LedDotBtn' TargetType='Button'>
    <Setter Property='Width' Value='28'/>
    <Setter Property='Height' Value='28'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='BorderThickness' Value='0'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='bd' CornerRadius='8' Background='{TemplateBinding Background}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='#12FFFFFF'/>
            </Trigger>
            <Trigger Property='IsPressed' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='#1FFFFFFF'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- Drawer 3-Segment Tab Buttons -->
  <Style x:Key='SegTabBtn' TargetType='Button'>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Foreground' Value='{StaticResource Subtle}'/>
    <Setter Property='BorderThickness' Value='0'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='FontWeight' Value='Medium'/>
    <Setter Property='Padding' Value='8,6,8,6'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='bd' CornerRadius='8' Background='{TemplateBinding Background}'
                  Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'
                              TextElement.Foreground='{TemplateBinding Foreground}'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter Property='Foreground' Value='#ECF0F8'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='SegTabBtnActive' TargetType='Button' BasedOn='{StaticResource SegTabBtn}'>
    <Setter Property='Background' Value='#1AFFFFFF'/>
    <Setter Property='Foreground' Value='#FFFFFF'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
  </Style>

  <!-- Subtle Ghost Pill Button (inline repair actions / empty-state release) -->
  <Style x:Key='GhostPillBtn' TargetType='Button'>
    <Setter Property='Background' Value='#18FFFFFF'/>
    <Setter Property='Foreground' Value='{StaticResource Text}'/>
    <Setter Property='BorderBrush' Value='#24FFFFFF'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='FontSize' Value='11.5'/>
    <Setter Property='FontWeight' Value='Medium'/>
    <Setter Property='Padding' Value='12,5,12,5'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='bd' CornerRadius='999' Background='{TemplateBinding Background}'
                  BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'
                  Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'
                              TextElement.Foreground='{TemplateBinding Foreground}'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='#28FFFFFF'/>
              <Setter TargetName='bd' Property='BorderBrush' Value='#40FFFFFF'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- Standard Dialog Buttons (retained for About/License modal) -->
  <Style x:Key='BtnBase' TargetType='Button'>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
    <Setter Property='FontSize' Value='12.5'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='BorderBrush' Value='Transparent'/>
    <Setter Property='HorizontalContentAlignment' Value='Center'/>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='bd' CornerRadius='8' Background='{TemplateBinding Background}'
                  BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'
                  Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'
                              VerticalAlignment='Center' TextElement.Foreground='{TemplateBinding Foreground}'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsEnabled' Value='False'><Setter TargetName='bd' Property='Opacity' Value='0.4'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='BtnPrimary' TargetType='Button' BasedOn='{StaticResource BtnBase}'>
    <Setter Property='Background' Value='{StaticResource Accent}'/>
    <Setter Property='Foreground' Value='{StaticResource AccentText}'/>
    <Setter Property='Padding' Value='16,8,16,8'/>
    <Style.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter Property='Background' Value='{StaticResource AccentHover}'/></Trigger>
    </Style.Triggers>
  </Style>

  <Style x:Key='BtnGhost' TargetType='Button' BasedOn='{StaticResource BtnBase}'>
    <Setter Property='Background' Value='{StaticResource Surface2}'/>
    <Setter Property='Foreground' Value='{StaticResource Text}'/>
    <Setter Property='BorderBrush' Value='{StaticResource BorderSoft}'/>
    <Setter Property='Padding' Value='14,7,14,7'/>
    <Style.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter Property='Background' Value='#242C42'/></Trigger>
    </Style.Triggers>
  </Style>

  <!-- Window Caption Buttons (44px tall) -->
  <Style x:Key='WinCaptionBtn' TargetType='Button'>
    <Setter Property='Width' Value='42'/>
    <Setter Property='Height' Value='44'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Foreground' Value='{StaticResource Muted}'/>
    <Setter Property='BorderThickness' Value='0'/>
    <Setter Property='FontSize' Value='11'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='bd' Background='{TemplateBinding Background}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' TextElement.Foreground='{TemplateBinding Foreground}'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='#14FFFFFF'/>
              <Setter Property='Foreground' Value='{StaticResource Text}'/>
            </Trigger>
            <Trigger Property='IsPressed' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='#1FFFFFFF'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='WinCloseBtn' TargetType='Button' BasedOn='{StaticResource WinCaptionBtn}'>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='bd' Background='{TemplateBinding Background}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' TextElement.Foreground='{TemplateBinding Foreground}'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='#D94452'/>
              <Setter Property='Foreground' Value='#FFFFFF'/>
            </Trigger>
            <Trigger Property='IsPressed' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='#B83240'/>
              <Setter Property='Foreground' Value='#FFFFFF'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- Glacier Slim Slider -->
  <Style x:Key='SliderThumb' TargetType='Thumb'>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Thumb'>
          <Grid Width='14' Height='14'>
            <Ellipse Fill='{StaticResource Accent}'/>
            <Ellipse Margin='3.5' Fill='#FFFFFF'/>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='SliderFill' TargetType='RepeatButton'>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='RepeatButton'>
          <Border Height='3.5' CornerRadius='2' VerticalAlignment='Center' Background='{StaticResource Accent}'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='SliderEmpty' TargetType='RepeatButton'>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='RepeatButton'>
          <Border Background='Transparent' Height='16'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='Slider'>
    <Setter Property='Height' Value='20'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Slider'>
          <Grid VerticalAlignment='Center'>
            <Border Height='3.5' CornerRadius='2' VerticalAlignment='Center' Background='#1EFFFFFF'/>
            <Track x:Name='PART_Track'>
              <Track.DecreaseRepeatButton><RepeatButton Command='Slider.DecreaseLarge' Style='{StaticResource SliderFill}'/></Track.DecreaseRepeatButton>
              <Track.Thumb><Thumb Style='{StaticResource SliderThumb}'/></Track.Thumb>
              <Track.IncreaseRepeatButton><RepeatButton Command='Slider.IncreaseLarge' Style='{StaticResource SliderEmpty}'/></Track.IncreaseRepeatButton>
            </Track>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- TextBox -->
  <Style TargetType='TextBox'>
    <Setter Property='Foreground' Value='{StaticResource Text}'/>
    <Setter Property='CaretBrush' Value='{StaticResource Text}'/>
    <Setter Property='Background' Value='#4005070B'/>
    <Setter Property='BorderBrush' Value='{StaticResource BorderSoft}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='8,6,8,6'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                  BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='8'>
            <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter Property='BorderBrush' Value='{StaticResource Accent}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- CheckBox -->
  <Style TargetType='CheckBox'>
    <Setter Property='Foreground' Value='{StaticResource Text}'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='CheckBox'>
          <StackPanel Orientation='Horizontal' Background='Transparent'>
            <Border x:Name='box' Width='17' Height='17' CornerRadius='5' VerticalAlignment='Center'
                    Background='#4005070B' BorderBrush='#28FFFFFF' BorderThickness='1'>
              <Path x:Name='check' Stretch='Uniform' Margin='3.5' Data='M0,5 L4,9 L11,0'
                    Stroke='#0A0E18' StrokeThickness='2.1' Visibility='Collapsed'/>
            </Border>
            <ContentPresenter Margin='8,0,0,0' VerticalAlignment='Center' TextElement.Foreground='{TemplateBinding Foreground}'/>
          </StackPanel>
          <ControlTemplate.Triggers>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='box' Property='Background' Value='{StaticResource Accent}'/>
              <Setter TargetName='box' Property='BorderBrush' Value='{StaticResource Accent}'/>
              <Setter TargetName='check' Property='Visibility' Value='Visible'/>
            </Trigger>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='box' Property='BorderBrush' Value='{StaticResource Accent}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- Compact Dark ComboBox -->
  <ControlTemplate x:Key='ComboToggle' TargetType='ToggleButton'>
    <Border x:Name='bd' Background='#10FFFFFF' BorderBrush='{StaticResource BorderSoft}'
            BorderThickness='1' CornerRadius='7'>
      <Path HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,9,0'
            Data='M0,0 L6,0 L3,4 Z' Fill='{StaticResource Muted}'/>
    </Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsMouseOver' Value='True'>
        <Setter TargetName='bd' Property='Background' Value='#18FFFFFF'/>
        <Setter TargetName='bd' Property='BorderBrush' Value='{StaticResource BorderHover}'/>
      </Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>
  <Style TargetType='ComboBox'>
    <Setter Property='Foreground' Value='{StaticResource Text}'/>
    <Setter Property='Height' Value='28'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBox'>
          <Grid>
            <ToggleButton Focusable='False' ClickMode='Press' Template='{StaticResource ComboToggle}'
                          IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'/>
            <Border Margin='9,0,24,0' ClipToBounds='True' IsHitTestVisible='False'>
              <ContentPresenter VerticalAlignment='Center' HorizontalAlignment='Stretch'
                                Content='{TemplateBinding SelectionBoxItem}'
                                ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'
                                ContentStringFormat='{TemplateBinding SelectionBoxItemStringFormat}'
                                TextElement.Foreground='{TemplateBinding Foreground}'>
                <ContentPresenter.Resources>
                  <DataTemplate DataType='{x:Type sys:String}'>
                    <TextBlock Text='{Binding}' TextTrimming='CharacterEllipsis' TextWrapping='NoWrap'/>
                  </DataTemplate>
                </ContentPresenter.Resources>
              </ContentPresenter>
            </Border>
            <Popup x:Name='PART_Popup' AllowsTransparency='True' Placement='Bottom' Focusable='False'
                   PopupAnimation='Fade' IsOpen='{TemplateBinding IsDropDownOpen}'>
              <Border Margin='0,4,0,0' Background='#FA121722' BorderBrush='{StaticResource BorderHover}'
                      BorderThickness='1' CornerRadius='8'
                      MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource Mode=FindAncestor, AncestorType={x:Type ComboBox}}}'>
                <ScrollViewer MaxHeight='240'><StackPanel IsItemsHost='True' Margin='4'/></ScrollViewer>
              </Border>
            </Popup>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='ComboBoxItem'>
    <Setter Property='Foreground' Value='{StaticResource Text}'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='Padding' Value='8,6,8,6'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBoxItem'>
          <Border x:Name='bd' Background='Transparent' CornerRadius='5' Padding='{TemplateBinding Padding}'>
            <ContentPresenter TextElement.Foreground='{TemplateBinding Foreground}'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='bd' Property='Background' Value='#18FFFFFF'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- Ultra-Slim 6px Capsule ScrollBar -->
  <Style x:Key='SbThumb' TargetType='Thumb'>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Thumb'>
          <Border x:Name='thumbBd' CornerRadius='3' Background='#1CFFFFFF' Margin='1,2,1,2'/>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='thumbBd' Property='Background' Value='#38FFFFFF'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='SbHidden' TargetType='RepeatButton'>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Opacity' Value='0'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='ScrollBar'>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Width' Value='6'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ScrollBar'>
          <Grid Background='Transparent'>
            <Track x:Name='PART_Track' IsDirectionReversed='True'>
              <Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageUpCommand' Style='{StaticResource SbHidden}'/></Track.DecreaseRepeatButton>
              <Track.Thumb><Thumb Style='{StaticResource SbThumb}'/></Track.Thumb>
              <Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageDownCommand' Style='{StaticResource SbHidden}'/></Track.IncreaseRepeatButton>
            </Track>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
    <Style.Triggers>
      <Trigger Property='Orientation' Value='Horizontal'>
        <Setter Property='Width' Value='Auto'/>
        <Setter Property='Height' Value='6'/>
        <Setter Property='Template'>
          <Setter.Value>
            <ControlTemplate TargetType='ScrollBar'>
              <Grid Background='Transparent'>
                <Track x:Name='PART_Track'>
                  <Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageLeftCommand' Style='{StaticResource SbHidden}'/></Track.DecreaseRepeatButton>
                  <Track.Thumb><Thumb Style='{StaticResource SbThumb}'/></Track.Thumb>
                  <Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageRightCommand' Style='{StaticResource SbHidden}'/></Track.IncreaseRepeatButton>
                </Track>
              </Grid>
            </ControlTemplate>
          </Setter.Value>
        </Setter>
      </Trigger>
    </Style.Triggers>
  </Style>

  <!-- Compact Dark Floating ToolTip -->
  <Style TargetType='ToolTip'>
    <Setter Property='Background' Value='#F50C0F17'/>
    <Setter Property='Foreground' Value='#E2E8F0'/>
    <Setter Property='BorderBrush' Value='#1CFFFFFF'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='8,4,8,4'/>
    <Setter Property='FontSize' Value='11.5'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ToolTip'>
          <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                  BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='6'
                  Padding='{TemplateBinding Padding}'>
            <ContentPresenter/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- Minimalist Tray Menu Items -->
  <Style x:Key='TrayMenuItem' TargetType='Button'>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='FontWeight' Value='Normal'/>
    <Setter Property='Foreground' Value='#E2E8F0'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='BorderThickness' Value='0'/>
    <Setter Property='Padding' Value='10,6,10,6'/>
    <Setter Property='HorizontalContentAlignment' Value='Left'/>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='bd' CornerRadius='7' Background='{TemplateBinding Background}'
                  Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'
                              VerticalAlignment='Center' TextElement.Foreground='{TemplateBinding Foreground}'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='#16FFFFFF'/>
            </Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='#16FFFFFF'/>
            </Trigger>
            <Trigger Property='IsPressed' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='#22FFFFFF'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='TrayMenuItemDanger' TargetType='Button' BasedOn='{StaticResource TrayMenuItem}'>
    <Setter Property='Foreground' Value='#F87171'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='bd' CornerRadius='7' Background='{TemplateBinding Background}'
                  Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'
                              VerticalAlignment='Center' TextElement.Foreground='{TemplateBinding Foreground}'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='#26EF4444'/>
            </Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='#26EF4444'/>
            </Trigger>
            <Trigger Property='IsPressed' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='#38EF4444'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

</ResourceDictionary>";
    }
}
