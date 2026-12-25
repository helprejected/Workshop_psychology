using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace MurmurBuddy
{
    internal static class InputMenu
    {
        internal static ToolStripMenuItem Create(Action<string> warn)
        {
            var menu = new ToolStripMenuItem("Input device");
            // Keep a submenu arrow before the first device scan.
            menu.DropDownItems.Add(Notice("Checking input devices..."));
            menu.DropDownOpening += delegate { Refresh(menu.DropDownItems, warn); };
            return menu;
        }

        private static ToolStripMenuItem Notice(string text)
        {
            return new ToolStripMenuItem(text) { Enabled = false };
        }

        private static string Label(string name)
        {
            return string.IsNullOrWhiteSpace(name) ? "Unnamed input" : name.Replace("&", "&&");
        }

        private static void Refresh(ToolStripItemCollection items, Action<string> warn)
        {
            while (items.Count > 0) items[items.Count - 1].Dispose();

            string saved = null;
            var status = Notice("No input selected");
            items.Add(status);
            try { saved = global::AudioInputs.Load(); }
            catch { status.Text = "Couldn't read saved input"; }

            Dictionary<string, string> devices;
            try { devices = global::AudioInputs.ListActive(); }
            catch { devices = null; }

            if (saved != null)
            {
                string name = null;
                try { name = global::AudioInputs.SavedName(); }
                catch { /* The ID still identifies the selection. */ }
                status.Text = (devices == null ? "Status unknown: " : "Disconnected: ") +
                    (string.IsNullOrWhiteSpace(name) ? "Saved input" : Label(name));
            }

            items.Add(new ToolStripSeparator());
            if (devices == null || devices.Count == 0)
            {
                items.Add(Notice(devices == null ? "Couldn't check input devices" : "No input devices connected"));
            }
            else
            {
                // Number identical names in endpoint order, never in discovery order.
                var names = StringComparer.CurrentCultureIgnoreCase;
                foreach (var group in devices.GroupBy(d => Label(d.Value), names).OrderBy(g => g.Key, names))
                {
                    int number = 0;
                    foreach (var device in group.OrderBy(d => d.Key, StringComparer.Ordinal))
                    {
                        string label = Label(device.Value);
                        if (group.Count() > 1) label += " (" + (++number) + ")";
                        var choice = new ToolStripMenuItem(label) { Checked = device.Key == saved };
                        if (choice.Checked) status.Text = "Connected: " + label;
                        choice.Click += delegate { Save(device.Key, device.Value, warn); };
                        items.Add(choice);
                    }
                }
            }

            if (saved != null)
            {
                items.Add(new ToolStripSeparator());
                items.Add("Clear selection", null, delegate { Save(null, null, warn); });
            }
        }

        private static void Save(string id, string name, Action<string> warn)
        {
            try { global::AudioInputs.Save(id, name); }
            catch { warn(id == null ? "Couldn't clear the saved input." : "Couldn't save the selected input."); }
        }
    }
}
