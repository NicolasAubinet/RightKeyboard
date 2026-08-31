using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using RightKeyboard.Config;
using RightKeyboard.Devices;
using RightKeyboard.Input;

namespace RightKeyboard.Ui
{
    /// <summary>
    /// Lists every keyboard RightKeyboard knows about, connected or not, and the layout assigned to
    /// each. Mappings can be created before a keyboard is plugged in and survive it being unplugged.
    /// </summary>
    public sealed class MappingsForm : Form
    {
        private readonly AppConfig config;
        private readonly DeviceRegistry registry;
        private readonly Action saveConfig;
        private readonly Action resetConfig;

        private readonly ListView deviceList = new ListView();
        private readonly Button assignButton = new Button();
        private readonly Button renameButton = new Button();
        private readonly Button forgetButton = new Button();

        public MappingsForm(AppConfig config, DeviceRegistry registry, Action saveConfig, Action resetConfig)
        {
            this.config = config;
            this.registry = registry;
            this.saveConfig = saveConfig;
            this.resetConfig = resetConfig;

            Text = "RightKeyboard - keyboards";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(640, 340);
            MinimumSize = new Size(520, 280);
            ShowInTaskbar = true;

            deviceList.View = View.Details;
            deviceList.FullRowSelect = true;
            deviceList.MultiSelect = false;
            deviceList.HideSelection = false;
            deviceList.Location = new Point(12, 12);
            deviceList.Size = new Size(616, 280);
            deviceList.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            deviceList.Columns.Add("Keyboard", 250);
            deviceList.Columns.Add("KeyboardLayout", 190);
            deviceList.Columns.Add("Status", 90);
            deviceList.Columns.Add("Identifier", 400);
            deviceList.SelectedIndexChanged += (sender, args) => UpdateButtons();
            deviceList.DoubleClick += (sender, args) => AssignLayout();

            assignButton.Text = "Assign layout...";
            assignButton.Size = new Size(110, 26);
            assignButton.Location = new Point(12, 302);
            assignButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            assignButton.Click += (sender, args) => AssignLayout();

            renameButton.Text = "Rename...";
            renameButton.Size = new Size(90, 26);
            renameButton.Location = new Point(128, 302);
            renameButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            renameButton.Click += (sender, args) => RenameDevice();

            forgetButton.Text = "Forget";
            forgetButton.Size = new Size(90, 26);
            forgetButton.Location = new Point(224, 302);
            forgetButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            forgetButton.Click += (sender, args) => ForgetDevice();

            var resetButton = new Button
            {
                Text = "Forget all...",
                Size = new Size(90, 26),
                Location = new Point(320, 302),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left
            };
            resetButton.Click += (sender, args) =>
            {
                resetConfig();
                Populate();
            };

            var closeButton = new Button
            {
                Text = "Close",
                Size = new Size(90, 26),
                Location = new Point(538, 302),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right
            };
            // This window is modeless, so DialogResult would not close it.
            closeButton.Click += (sender, args) => Close();

            Controls.AddRange(new Control[] { deviceList, assignButton, renameButton, forgetButton, resetButton, closeButton });
            AcceptButton = closeButton;

            Populate();
        }

        /// <summary>Rebuilds the list, e.g. after a keyboard was plugged in or out.</summary>
        public void Reload()
        {
            Populate();
        }

        /// <summary>A row is either a connected device, a remembered mapping, or both.</summary>
        private sealed class Row
        {
            public string StableId;
            public string HardwareId;
            public string Name;
            public bool Connected;
            public string Status;
            public DeviceMapping Mapping;
        }

        private void Populate()
        {
            registry.Refresh();

            var rows = new Dictionary<string, Row>(StringComparer.OrdinalIgnoreCase);

            foreach (KeyboardDevice device in registry.GetAttachedDevices())
            {
                rows[device.StableId] = new Row
                {
                    StableId = device.StableId,
                    HardwareId = device.HardwareId,
                    Name = device.Description,
                    Connected = true,
                    Status = "Connected",
                    Mapping = config.Find(device.StableId, device.HardwareId)
                };
            }

            // Always listed: there is no plugging it in to make it appear, and it is the only place
            // a steno keyboard - which types through its engine rather than as itself - can be given
            // a layout.
            rows[KeyboardDevice.InjectedStableId] = new Row
            {
                StableId = KeyboardDevice.Injected.StableId,
                HardwareId = KeyboardDevice.Injected.HardwareId,
                Name = KeyboardDevice.Injected.Description,
                Connected = true,
                Status = "Always",
                Mapping = config.Find(KeyboardDevice.Injected.StableId, KeyboardDevice.Injected.HardwareId)
            };

            foreach (DeviceMapping mapping in config.Devices)
            {
                if (rows.Values.Any(row => row.Mapping == mapping))
                {
                    continue;
                }
                rows[mapping.StableId] = new Row
                {
                    StableId = mapping.StableId,
                    HardwareId = mapping.HardwareId,
                    Name = mapping.Name,
                    Connected = false,
                    Status = "Remembered",
                    Mapping = mapping
                };
            }

            deviceList.BeginUpdate();
            deviceList.Items.Clear();
            foreach (Row row in rows.Values.OrderByDescending(row => row.Connected).ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                string layoutText = row.Mapping == null
                    ? "(not set)"
                    : row.Mapping.Ignored ? "(ignored)" : row.Mapping.LayoutName ?? row.Mapping.Hkl;

                var item = new ListViewItem(new[]
                {
                    row.Mapping?.Name ?? row.Name,
                    layoutText,
                    row.Status,
                    row.StableId
                })
                {
                    Tag = row,
                    ForeColor = row.Connected ? SystemColors.WindowText : SystemColors.GrayText
                };
                deviceList.Items.Add(item);
            }
            deviceList.EndUpdate();

            UpdateButtons();
        }

        private Row SelectedRow => deviceList.SelectedItems.Count > 0 ? (Row)deviceList.SelectedItems[0].Tag : null;

        private void UpdateButtons()
        {
            bool hasSelection = SelectedRow != null;
            assignButton.Enabled = hasSelection;
            renameButton.Enabled = hasSelection;
            forgetButton.Enabled = hasSelection && SelectedRow.Mapping != null;
        }

        private void AssignLayout()
        {
            Row row = SelectedRow;
            if (row == null)
            {
                return;
            }

            IReadOnlyList<KeyboardLayout> layouts = LayoutCatalog.GetInstalledLayouts();
            KeyboardLayout current = row.Mapping != null && KeyboardLayout.TryParseHex(row.Mapping.Hkl, out uint hkl)
                ? layouts.FirstOrDefault(layout => layout.Hkl == hkl)
                : null;

            using var dialog = new LayoutSelectionDialog(row.Name, layouts, current);
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            DeviceMapping mapping = row.Mapping;
            if (mapping == null)
            {
                mapping = new DeviceMapping { StableId = row.StableId, HardwareId = row.HardwareId, Name = row.Name };
                config.Devices.Add(mapping);
            }

            mapping.Hkl = dialog.SelectedLayout.ToHexString();
            mapping.LayoutName = dialog.SelectedLayout.Name;
            mapping.Ignored = false;

            saveConfig();
            Populate();
        }

        private void RenameDevice()
        {
            Row row = SelectedRow;
            if (row == null)
            {
                return;
            }

            string name = TextPrompt.Show(this, "Name for this keyboard:", row.Mapping?.Name ?? row.Name);
            if (name == null)
            {
                return;
            }

            DeviceMapping mapping = row.Mapping;
            if (mapping == null)
            {
                mapping = new DeviceMapping { StableId = row.StableId, HardwareId = row.HardwareId, Ignored = true };
                config.Devices.Add(mapping);
            }
            mapping.Name = name;

            saveConfig();
            Populate();
        }

        private void ForgetDevice()
        {
            Row row = SelectedRow;
            if (row?.Mapping == null)
            {
                return;
            }

            config.Devices.Remove(row.Mapping);
            saveConfig();
            Populate();
        }
    }
}
