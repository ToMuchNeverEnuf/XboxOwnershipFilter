using Playnite.SDK;
using System.Collections.Generic;
using System.Windows.Input;

namespace XboxOwnershipFilter.ViewModels
{
    public enum DetectionChoice
    {
        Later = 0,
        Apply = 1,
        Review = 2,
        Report = 3
    }

    /// <summary>
    /// Backs the post-detection prompt. This is a custom window rather than a message box
    /// because Playnite's option dialog lays every button out in a single row, and four
    /// descriptive labels do not fit.
    /// </summary>
    public class DetectionResultViewModel : ObservableObject
    {
        public string Headline { get; set; }
        public string Detail { get; set; }
        public string Breakdown { get; set; }
        public string Incomplete { get; set; }
        public string Caveat { get; set; }

        public DetectionChoice Choice { get; private set; } = DetectionChoice.Later;

        public ICommand ApplyCommand { get { return Close(DetectionChoice.Apply); } }
        public ICommand ReviewCommand { get { return Close(DetectionChoice.Review); } }
        public ICommand ReportCommand { get { return Close(DetectionChoice.Report); } }
        public ICommand LaterCommand { get { return Close(DetectionChoice.Later); } }

        private ICommand Close(DetectionChoice choice)
        {
            return new RelayCommand<System.Windows.Window>(window =>
            {
                Choice = choice;
                if (window != null)
                {
                    window.Close();
                }
            });
        }
    }
}
