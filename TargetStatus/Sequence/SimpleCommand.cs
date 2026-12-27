using System;
using System.Windows.Input;

namespace Nina.Plugin.TargetStatus.Sequence {

    /// <summary>Minimal ICommand.</summary>
    public sealed class SimpleCommand : ICommand {
        private readonly Action execute;
        public SimpleCommand(Action execute) { this.execute = execute; }
        public bool CanExecute(object parameter) => true;
        public void Execute(object parameter) => execute();
        public event EventHandler CanExecuteChanged { add { } remove { } }
    }
}
