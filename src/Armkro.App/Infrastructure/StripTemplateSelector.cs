using System.Windows;
using System.Windows.Controls;
using Armkro.App.Browser;

namespace Armkro.App.Infrastructure;

/// <summary>The tab strips show tabs and, in front of each tab group, the group's label.</summary>
public sealed class StripTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Tab { get; set; }

    public DataTemplate? Group { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) => item is TabGroup ? Group : Tab;
}
