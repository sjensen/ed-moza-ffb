using System.Windows;
using System.Windows.Controls;

namespace EdMoza.WindowsUI.Controls;

public class NumericUpDown : Control
{
    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(
            nameof(Value),
            typeof(decimal),
            typeof(NumericUpDown),
            new FrameworkPropertyMetadata(0m, OnValueChanged));

    public static readonly DependencyProperty MinimumProperty =
        DependencyProperty.Register(
            nameof(Minimum),
            typeof(decimal),
            typeof(NumericUpDown),
            new FrameworkPropertyMetadata(decimal.MinValue));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(
            nameof(Maximum),
            typeof(decimal),
            typeof(NumericUpDown),
            new FrameworkPropertyMetadata(decimal.MaxValue));

    public decimal Value
    {
        get => (decimal)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public decimal Minimum
    {
        get => (decimal)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public decimal Maximum
    {
        get => (decimal)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public NumericUpDown()
    {
        DefaultStyleKey = typeof(NumericUpDown);
        Focusable = true;
    }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is NumericUpDown control && control.IsLoaded)
        {
            control.UpdateTextBox();
        }
    }
    
    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        UpdateTextBox();
    }

    private void UpdateTextBox()
    {
        TextBox? textBox = GetTemplateChild("PART_TextBox") as TextBox;
        if (textBox != null)
        {
            textBox.Text = Value.ToString();
        }
    }
}
