using Playnite.SDK;
using Playnite.SDK.Data;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using XboxOwnershipFilter.Models;

namespace XboxOwnershipFilter.Settings
{
    public class FilterSettingsViewModel : ObservableObject, ISettings
    {
        private readonly XboxOwnershipFilterPlugin plugin;
        private FilterSettings editingClone;

        private FilterSettings settings;
        public FilterSettings Settings
        {
            get => settings;
            set { settings = value; OnPropertyChanged(); }
        }

        public List<FilterAction> AvailableActions { get; } =
            System.Enum.GetValues(typeof(FilterAction)).Cast<FilterAction>().ToList();

        public ICommand OpenManagerCommand => new RelayCommand<object>(_ => plugin.OpenManager());

        public ICommand PreviewCommand => new RelayCommand<object>(_ => plugin.ShowDryRun());

        public FilterSettingsViewModel(XboxOwnershipFilterPlugin plugin)
        {
            this.plugin = plugin;

            var saved = plugin.LoadPluginSettings<FilterSettings>();
            Settings = saved ?? new FilterSettings();
        }

        public void BeginEdit()
        {
            editingClone = Serialization.GetClone(Settings);
        }

        public void CancelEdit()
        {
            Settings = editingClone;
        }

        public void EndEdit()
        {
            plugin.SavePluginSettings(Settings);
        }

        public bool VerifySettings(out List<string> errors)
        {
            errors = new List<string>();

            if (string.IsNullOrEmpty(Settings.TagName))
            {
                errors.Add("Tag name cannot be empty.");
            }

            return errors.Count == 0;
        }
    }
}
