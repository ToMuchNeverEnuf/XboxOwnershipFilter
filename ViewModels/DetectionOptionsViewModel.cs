using Playnite.SDK;
using System.Collections.Generic;
using System.Windows.Input;
using XboxOwnershipFilter.Models;

namespace XboxOwnershipFilter.ViewModels
{
    /// <summary>
    /// Backs the prompt shown before a detection run. Asking first rather than afterwards
    /// matters: the alternative is a dialog that reports a number the user then has to
    /// mentally re-derive under different assumptions.
    /// </summary>
    public class DetectionOptionsViewModel : ObservableObject
    {
        public DetectionOptions Options { get; set; } = new DetectionOptions();

        public bool Confirmed { get; private set; }

        public ICommand RunCommand
        {
            get { return Close(true); }
        }

        public ICommand CancelCommand
        {
            get { return Close(false); }
        }

        private ICommand Close(bool confirmed)
        {
            return new RelayCommand<System.Windows.Window>(window =>
            {
                Confirmed = confirmed;
                if (window != null)
                {
                    window.Close();
                }
            });
        }
    }
}
