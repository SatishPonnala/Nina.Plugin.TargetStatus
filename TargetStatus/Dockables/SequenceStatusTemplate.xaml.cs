using System.ComponentModel.Composition;
using System.Windows;

namespace Nina.Plugin.TargetStatus.Dockables {

    [Export(typeof(ResourceDictionary))]
    public partial class SequenceStatusTemplate : ResourceDictionary {
        public SequenceStatusTemplate() {
            InitializeComponent();
        }
    }
}
