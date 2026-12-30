// A small portable stand-in for the WinForms members used by the Memory tab. The production
// BallooningPage, HostMemoryRow and HostMemoryControls sources are compiled against it (see
// XenCenterLib.Tests.csproj), so their subscription and rebuild logic runs on any OS. Native
// windows, layout, painting, MemoryRowLabel and the VM row controls are not represented.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using XenAPI;

namespace System.Windows.Forms
{
    [Flags] public enum ControlStyles { DoubleBuffer = 1, AllPaintingInWmPaint = 2, Opaque = 4, UserPaint = 8 }
    [Flags] public enum AnchorStyles { Top = 1, Left = 2 }
    public enum LinkBehavior { AlwaysUnderline, NeverUnderline }
    public class CreateParams { public int ExStyle { get; set; } }
    public class PaintEventArgs : EventArgs { }
    public class LinkLabelLinkClickedEventArgs : EventArgs { }
    public sealed class Link { public bool Enabled { get; set; } }
    public readonly struct Padding { public int Top => 0; public int Left => 0; }

    public class Control : IDisposable
    {
        public List<Control> Controls { get; } = new List<Control>();
        public string Text { get; set; }
        public bool Visible { get; set; } = true;
        public int Top { get; set; }
        public int Left { get; set; }
        public int Height { get; set; } = 20;
        public int Width { get; set; }
        public AnchorStyles Anchor { get; set; }
        public Padding Padding => default;
        public ScrollProperties VerticalScroll { get; } = new ScrollProperties();
        public ScrollProperties HorizontalScroll { get; } = new ScrollProperties();
        public event EventHandler Resize { add { } remove { } }
        public LinkBehavior LinkBehavior { get; set; }
        public Link[] Links { get; } = { new Link() };
        public bool IsDisposed { get; private set; }
        internal int LayoutSuspensions { get; private set; }
        protected virtual CreateParams CreateParams => new CreateParams();
        protected virtual void OnPaint(PaintEventArgs e) { }
        protected void SetStyle(ControlStyles style, bool value) { }
        public void SuspendLayout() => LayoutSuspensions++;
        public void ResumeLayout() { }
        public void Refresh() { }
        public void Dispose() => Dispose(true);

        protected virtual void Dispose(bool disposing)
        {
            if (disposing)
                foreach (Control child in Controls.ToArray())
                    child.Dispose();
            IsDisposed = true;
        }

        public sealed class ScrollProperties
        {
            public int Value { get; set; }
            public int Maximum => int.MaxValue;
        }
    }

    public class UserControl : Control { }
}

namespace XenAdmin
{
    internal static class Program
    {
        private static readonly Queue<Action> Pending = new Queue<Action>();
        public static object MainWindow { get; set; }
        public static void BeginInvoke(object owner, Action action) => Pending.Enqueue(action);
        public static void AssertOnEventThread() { }

        public static CollectionChangeEventHandler ProgramInvokeHandler(CollectionChangeEventHandler handler) =>
            (sender, e) => BeginInvoke(MainWindow, () => handler(sender, e));

        /// <summary>Runs queued UI work, including work it queues, like the message loop would.</summary>
        public static void Drain()
        {
            while (Pending.Count > 0)
                Pending.Dequeue()();
        }

        public static void Discard() => Pending.Clear();
    }
}

namespace XenAdmin.Properties
{
    internal sealed class Settings
    {
        public static Settings Default { get; } = new Settings();
        public bool ShowHiddenVMs { get; set; }
    }
}

namespace XenAdmin.TabPages
{
    public class BaseTabPage : System.Windows.Forms.UserControl
    {
        protected readonly System.Windows.Forms.Control pageContainerPanel = new System.Windows.Forms.Control();
        protected readonly System.Windows.Forms.Control Banner = new System.Windows.Forms.Control();
        public virtual string HelpID => "";
        public virtual void PageHidden() { }
    }

    public partial class BallooningPage
    {
        private IContainer components = null;
        private void InitializeComponent() { }
        internal int RebuildCount => pageContainerPanel.LayoutSuspensions;
        internal int SelectionGeneration => selectionGeneration;
        internal Host[] DisplayedHosts => hosts.ToArray();
        internal VM[] DisplayedVMs => vms.ToArray();
        internal System.Windows.Forms.Control[] Rows => pageContainerPanel.Controls.ToArray();
    }
}

namespace XenAdmin.Controls.Ballooning
{
    public partial class HostMemoryRow
    {
        private readonly HostMemoryControls hostMemoryControls = new HostMemoryControls();
        private readonly MemoryRowLabel memoryRowLabel = new MemoryRowLabel();
        private void InitializeComponent() => Controls.Add(hostMemoryControls);
        internal HostMemoryControls MemoryControls => hostMemoryControls;
    }

    public partial class HostMemoryControls
    {
        private readonly System.Windows.Forms.Control valueControlDomain = new System.Windows.Forms.Control();
        private readonly System.Windows.Forms.Control valueTotal = new System.Windows.Forms.Control();
        private readonly System.Windows.Forms.Control valueUsed = new System.Windows.Forms.Control();
        private readonly System.Windows.Forms.Control valueAvail = new System.Windows.Forms.Control();
        private readonly System.Windows.Forms.Control valueTotDynMax = new System.Windows.Forms.Control();
        private readonly System.Windows.Forms.Control labelOvercommit = new System.Windows.Forms.Control();
        private readonly HostShinyBar hostShinyBar = new HostShinyBar();
        private void InitializeComponent() { }
        internal Host Host => _host;
        internal IReadOnlyList<VM> WatchedVMs => subscribedVMs;
    }

    internal sealed class HostShinyBar { public void Initialize(Host host, long xen, long dom0) { } }

    internal sealed class MemoryRowLabel
    {
        public void Initialize(bool expanded, params IXenObject[] objs) { }
        public void UnsubscribeEvents() { }
    }

    public class VMMemoryRow : System.Windows.Forms.UserControl
    {
        public VMMemoryRow(List<VM> vms, bool expanded) { VMs = vms; Expanded = expanded; }
        public List<VM> VMs { get; }
        public bool Expanded { get; }
        public int Unregistrations { get; private set; }
        internal void UnregisterHandlers() => Unregistrations++;
    }
}

namespace XenAdmin.Dialogs
{
    internal sealed class ControlDomainMemoryDialog : IDisposable
    {
        public ControlDomainMemoryDialog(Host host) { }
        public void ShowDialog(object owner) { }
        public void Dispose() { }
    }
}
