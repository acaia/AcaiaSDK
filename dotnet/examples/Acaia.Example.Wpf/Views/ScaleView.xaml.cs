using System.Windows.Controls;

namespace Acaia.Example.Wpf.Views;

/// <summary>The screen of one connected scale: its readings, its commands, and the raw data log.</summary>
public partial class ScaleView : UserControl
{
    /// <summary>Creates the view. Its data context is a <see cref="ViewModels.ScaleViewModel"/>.</summary>
    public ScaleView() => InitializeComponent();
}
