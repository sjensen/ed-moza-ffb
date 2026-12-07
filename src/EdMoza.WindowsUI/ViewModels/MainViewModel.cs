using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using EdMoza.WindowsUI.Models;

namespace EdMoza.WindowsUI.ViewModels;

public enum ViewState
{
    Configure,
    Diagnostics
}

public enum EffectType
{
    None = 0,
    Constant = 1,
    Ramp = 2,
    Square = 3,
    Sine = 4,
    Triangle = 5,
    SawtoothUp = 6,
    SawtoothDown = 7,
    Spring = 8,
    Damper = 9,
    Inertia = 10,
    Friction = 11
}

public class MainViewModel : INotifyPropertyChanged
{
    private Config _config = new();
    private ViewState _currentView = ViewState.Configure;
    private string _configFilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
    private string _errorMessage = string.Empty;
    private bool _isBusy = false;

    public ViewState CurrentView
    {
        get => _currentView;
        set { _currentView = value; OnPropertyChanged(nameof(CurrentView)); }
    }

    public Config Config
    {
        get => _config;
        set { _config = value; OnPropertyChanged(nameof(Config)); OnPropertyChanged(nameof(EffectsList)); }
    }

    public ObservableCollection<EffectConfig> EffectsList
    {
        get
        {
            var list = new ObservableCollection<EffectConfig>();
            foreach (var effect in Config.Effects)
            {
                list.Add(effect);
            }
            return list;
        }
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        set { _errorMessage = value; OnPropertyChanged(nameof(ErrorMessage)); }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set { _isBusy = value; OnPropertyChanged(nameof(IsBusy)); }
    }

    public Dictionary<string, EffectType> EffectTypeMap { get; } = new()
    {
        { "constant", EffectType.Constant },
        { "ramp", EffectType.Ramp },
        { "square", EffectType.Square },
        { "sine", EffectType.Sine },
        { "triangle", EffectType.Triangle },
        { "sawtoothUp", EffectType.SawtoothUp },
        { "sawtoothDown", EffectType.SawtoothDown },
        { "spring", EffectType.Spring },
        { "damper", EffectType.Damper },
        { "inertia", EffectType.Inertia },
        { "friction", EffectType.Friction }
    };

    public MainViewModel()
    {
        LoadConfig();
    }

    public void LoadConfig()
    {
        if (File.Exists(_configFilePath))
        {
            try
            {
                string json = File.ReadAllText(_configFilePath);
                Config = JsonSerializer.Deserialize<Config>(json) ?? new Config();
                OnPropertyChanged(nameof(Config));
                OnPropertyChanged(nameof(EffectsList));
            }
            catch (JsonException ex)
            {
                ErrorMessage = $"Failed to load config: {ex.Message}";
                Config = new Config();
            }
        }
    }

    public void SaveConfig()
    {
        if (ValidateConfig(out var errors))
        {
            IsBusy = true;
            Task.Run(() =>
            {
                try
                {
                    string json = JsonSerializer.Serialize(Config, new JsonSerializerOptions { WriteIndented = true });
                    File.WriteAllText(_configFilePath, json);
                    ErrorMessage = string.Empty;
                }
                catch (Exception ex)
                {
                    ErrorMessage = $"Failed to save config: {ex.Message}";
                }
                finally
                {
                    IsBusy = false;
                }
            });
        }
    }

    public void ResetConfig()
    {
        if (IsBusy) return;
        
        IsBusy = true;
        Task.Run(() =>
        {
            Config = new Config();
            OnPropertyChanged(nameof(Config));
            OnPropertyChanged(nameof(EffectsList));
            SaveConfig();
            IsBusy = false;
        });
    }

    public void AddEffect()
    {
        var newEffect = new EffectConfig
        {
            Id = $"Effect_{EffectsList.Count + 1}",
            Type = "sine",
            Mag = 0.5,
            DurationMs = 300,
            Axis = "both",
            Enabled = true
        };
        Config.Effects.Add(newEffect);
        OnPropertyChanged(nameof(EffectsList));
    }

    public void RemoveEffect(EffectConfig effect)
    {
        Config.Effects.Remove(effect);
        OnPropertyChanged(nameof(EffectsList));
    }

    public void SwitchView(ViewState view)
    {
        CurrentView = view;
    }

    public void ImportConfig(string path)
    {
        if (!File.Exists(path))
        {
            ErrorMessage = $"Config file not found: {path}";
            return;
        }

        try
        {
            string json = File.ReadAllText(path);
            var imported = JsonSerializer.Deserialize<Config>(json);
            if (imported == null)
            {
                ErrorMessage = "Failed to parse imported config";
                return;
            }
            Config = imported;
            OnPropertyChanged(nameof(Config));
            OnPropertyChanged(nameof(EffectsList));
            SaveConfig();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to import config: {ex.Message}";
        }
    }

    public bool ValidateConfig(out List<string> errors)
    {
        errors = new List<string>();

        if (_config.MasterGain < 0 || _config.MasterGain > 1)
            errors.Add("masterGain must be in [0, 1]");

        if (_config.Engine.IndexStart < 1 || _config.Engine.IndexEnd > 80 || _config.Engine.IndexEnd < _config.Engine.IndexStart)
            errors.Add("engine index range invalid (1–80)");

        foreach (var effect in Config.Effects)
        {
            if (effect.Mag < 0 || effect.Mag > 1)
                errors.Add($"Effect '{effect.Id}': mag must be in [0, 1]");

            if (effect.DurationMs == 0 || effect.DurationMs > 65535)
                errors.Add($"Effect '{effect.Id}': durationMs must be in (0, 65535]");

            var type = EffectTypeMap.TryGetValue(effect.Type, out var et);
            if (!type)
                errors.Add($"Effect '{effect.Id}': invalid type '{effect.Type}'");

            if (effect.Axis != "x" && effect.Axis != "y" && effect.Axis != "both")
                errors.Add($"Effect '{effect.Id}': axis must be x, y, or both");
        }

        return errors.Count == 0;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged(string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
