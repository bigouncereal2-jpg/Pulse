using System.Windows;
using Pulse.ViewModels;

namespace Pulse.Views;

public partial class HistoryView : System.Windows.Controls.UserControl
{
    public HistoryView() => InitializeComponent();

    void Chart_HoverIndexChanged(object? sender, int index)
    {
        if (sender is FrameworkElement { DataContext: HistoryChartVM chart } && DataContext is HistoryVM vm) vm.OnHover(chart, index);
    }

    void Chart_PointClicked(object? sender, int index)
    {
        if (sender is FrameworkElement { DataContext: HistoryChartVM chart } && DataContext is HistoryVM vm) vm.OnClick(chart, index);
    }
}
