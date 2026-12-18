using System.Windows.Data;

namespace Armchro.App.Infrastructure;

/// <summary>
/// Two-way binding used by the settings UI: updates the settings object immediately and raises
/// Binding.SourceUpdated so the window can save and apply the change live.
/// </summary>
public sealed class SettingBinding : Binding
{
    public SettingBinding()
    {
        Initialize();
    }

    public SettingBinding(string path)
        : base(path)
    {
        Initialize();
    }

    private void Initialize()
    {
        Mode = BindingMode.TwoWay;
        UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged;
        NotifyOnSourceUpdated = true;
    }
}
