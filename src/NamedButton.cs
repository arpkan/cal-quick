using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;

namespace CalQuick
{
    /// <summary>
    /// A button that screen readers can always name: the name set in code, else the visible words, else the tooltip.
    /// With <see cref="IsOn"/> set it is announced as a switch, on or off.
    /// </summary>
    internal sealed class NamedButton : Button
    {
        private bool? _isOn;

        public bool? IsOn
        {
            get => _isOn;
            set
            {
                bool? old = _isOn;
                _isOn = value;
                if (old.HasValue && value.HasValue && old != value &&
                    UIElementAutomationPeer.FromElement(this) is Peer peer)
                    peer.RaisePropertyChangedEvent(TogglePatternIdentifiers.ToggleStateProperty, ToState(old), ToState(value));
            }
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        internal string SpokenName()
        {
            string set = AutomationProperties.GetName(this);
            if (!string.IsNullOrWhiteSpace(set)) return set;
            string words = string.Join(" ", VisibleWords(Content));
            if (words.Any(char.IsLetterOrDigit)) return words;
            return ToolTip as string ?? words;
        }

        private static IEnumerable<string> VisibleWords(object? content)
        {
            switch (content)
            {
                case string s:
                    yield return s;
                    break;
                case TextBlock tb:
                    yield return tb.Text;
                    break;
                case DependencyObject d:
                    foreach (object child in LogicalTreeHelper.GetChildren(d))
                        foreach (string s in VisibleWords(child)) yield return s;
                    break;
            }
        }

        private static ToggleState ToState(bool? on) => on == true ? ToggleState.On : ToggleState.Off;

        private sealed class Peer : ButtonAutomationPeer, IToggleProvider
        {
            private readonly NamedButton _owner;

            public Peer(NamedButton owner) : base(owner) => _owner = owner;

            protected override string GetNameCore() => _owner.SpokenName();

            public override object GetPattern(PatternInterface pattern) =>
                pattern == PatternInterface.Toggle && _owner.IsOn.HasValue ? this : base.GetPattern(pattern);

            public ToggleState ToggleState => ToState(_owner.IsOn);

            public void Toggle()
            {
                if (!IsEnabled()) throw new ElementNotEnabledException();
                _owner.Dispatcher.BeginInvoke(new Action(_owner.OnClick));
            }
        }
    }
}
