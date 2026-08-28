using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using RightKeyboard.Config;
using RightKeyboard.Devices;
using RightKeyboard.Input;
using RightKeyboard.Ui;
using RightKeyboard.Win32;

namespace RightKeyboard
{
    /// <summary>
    /// Hidden message-only window that owns the raw input registration and the tray icon.
    /// </summary>
    public sealed class MainForm : Form
    {
        private readonly AppConfig config;
        private readonly DeviceRegistry registry;
        private readonly KeyboardWatcher watcher;

        private readonly NotifyIcon trayIcon = new NotifyIcon();
        private readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
        private ToolStripMenuItem fixFirstKeystrokeItem;
        private ToolStripMenuItem promptItem;
        private ToolStripMenuItem autostartItem;
        private ToolStripMenuItem loggingItem;

        private readonly Timer arbitrationTimeout = new Timer();

        private LowLevelKeyboardHook hook;
        private MappingsForm mappingsForm;
        private bool promptOpen;
        private readonly bool isFirstRun;
        private readonly HashSet<string> promptedThisSession = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public MainForm()
        {
            isFirstRun = !System.IO.File.Exists(ConfigStore.FilePath);
            config = ConfigStore.Load();
            Log.Enabled = config.LoggingEnabled;
            Log.Write("RightKeyboard starting, config at " + ConfigStore.FilePath);

            registry = new DeviceRegistry();
            watcher = new KeyboardWatcher(registry, config);
            watcher.UnknownDeviceUsed += OnUnknownDeviceUsed;
            watcher.SystemLayoutChangeRequested += OnSystemLayoutChangeRequested;

            // Backstop only. A held keystroke is normally released the moment the raw input naming
            // the keyboard reaches the message loop, not when this fires.
            arbitrationTimeout.Interval = KeyboardWatcher.MaxArbitrationMs;
            arbitrationTimeout.Tick += (sender, args) =>
            {
                arbitrationTimeout.Stop();
                watcher.CompleteArbitration(true);
            };
            watcher.ArbitrationStarted += () =>
            {
                arbitrationTimeout.Stop();
                arbitrationTimeout.Start();
            };
            watcher.ArbitrationFinished += () => arbitrationTimeout.Stop();

            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            ShowInTaskbar = false;
            WindowState = FormWindowState.Minimized;
            Text = "RightKeyboard";
            ClientSize = new Size(1, 1);

            BuildTrayMenu();
        }

        #region Lifetime

        /// <summary>Keeps the form off screen while still creating the handle raw input needs.</summary>
        protected override void SetVisibleCore(bool value)
        {
            if (!IsHandleCreated)
            {
                CreateHandle();
            }
            base.SetVisibleCore(false);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);

            watcher.Attach(Handle);

            // RIDEV_DEVNOTIFY is what v1 was missing: without it nothing tells us a keyboard was
            // plugged back in, and its new device handle stays unknown.
            var keyboards = new RAWINPUTDEVICE(1, 6, API.RIDEV_INPUTSINK | API.RIDEV_DEVNOTIFY, Handle);
            if (!API.RegisterRawInputDevices(keyboards))
            {
                MessageBox.Show(
                    "RightKeyboard could not register for keyboard input and will not be able to detect which keyboard you are typing on.",
                    "RightKeyboard", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            // Installed only once the window exists: the hook drains raw input from this window queue.
            ApplyHookSetting();

            // The tray icon is the only sign this is running, and Windows 11 files new ones away in
            // the overflow, so say so once rather than leaving the user hunting for it.
            if (isFirstRun)
            {
                trayIcon.ShowBalloonTip(7000, "RightKeyboard is running",
                    "Look for the keyboard icon in the notification area, under the arrow next to the clock.",
                    ToolTipIcon.Info);
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            hook?.Dispose();
            trayIcon.Visible = false;
            trayIcon.Dispose();
            base.OnFormClosed(e);
        }

        #endregion

        #region Message handling

        protected override void WndProc(ref Message message)
        {
            switch (message.Msg)
            {
                case API.WM_INPUT:
                    OnRawInput(message.LParam);
                    break;

                case API.WM_INPUT_DEVICE_CHANGE:
                    OnDeviceChange(message.WParam.ToInt32());
                    break;

            }

            base.WndProc(ref message);
        }

        private void OnRawInput(IntPtr rawInputHandle)
        {
            if (promptOpen)
            {
                return;
            }

            watcher.ProcessRawInput(rawInputHandle);

            // With the hook installed the switch happens there, synchronously, before the key is
            // delivered. Doing it here as well would only re-apply what is already active. Detecting
            // an unmapped keyboard still has to happen here, because the hook never sees keystrokes
            // that a steno or macro engine has already swallowed.
            if (hook == null || !hook.IsInstalled)
            {
                watcher.ApplyLayoutForCurrentDevice();
            }
            else
            {
                watcher.NotifyIfCurrentDeviceUnmapped();
            }
        }

        private void OnDeviceChange(int change)
        {
            Log.Write(change == API.GIDC_ARRIVAL ? "Keyboard connected" : "Keyboard disconnected");
            registry.Refresh();
            watcher.InvalidateCurrentDevice();
            BeginInvoke(new Action(RefreshMappingsFormIfOpen));
        }

        private void OnSystemLayoutChangeRequested(uint hkl)
        {
            // Runs on the message loop rather than inside the hook: the broadcast is far too slow
            // to sit on the keystroke path.
            BeginInvoke(new Action(() => LayoutSwitcher.ApplyToSystem(hkl)));
        }

        private void OnUnknownDeviceUsed(KeyboardDevice device)
        {
            if (!config.PromptForUnknownDevices || promptOpen || !promptedThisSession.Add(device.StableId))
            {
                return;
            }

            // Never opened from the hook callback directly: a modal dialog there would block input.
            BeginInvoke(new Action(() => PromptForLayout(device)));
        }

        #endregion

        #region Configuration

        private void PromptForLayout(KeyboardDevice device)
        {
            if (promptOpen)
            {
                return;
            }

            promptOpen = true;
            watcher.Paused = true;
            try
            {
                IReadOnlyList<KeyboardLayout> layouts = LayoutCatalog.GetInstalledLayouts();
                if (layouts.Count == 0)
                {
                    return;
                }

                using var dialog = new LayoutSelectionDialog(device.Description, layouts, null);
                DialogResult result = dialog.ShowDialog(this);

                if (result != DialogResult.OK && !dialog.Ignored)
                {
                    return;
                }

                var mapping = new DeviceMapping
                {
                    StableId = device.StableId,
                    HardwareId = device.HardwareId,
                    Name = device.Description,
                    Ignored = dialog.Ignored
                };

                if (dialog.SelectedLayout != null)
                {
                    mapping.Hkl = dialog.SelectedLayout.ToHexString();
                    mapping.LayoutName = dialog.SelectedLayout.Name;
                }

                config.Devices.RemoveAll(existing => string.Equals(existing.StableId, device.StableId, StringComparison.OrdinalIgnoreCase));
                config.Devices.Add(mapping);
                SaveConfig();

                if (dialog.SelectedLayout != null)
                {
                    LayoutSwitcher.ApplyToForeground(API.GetForegroundWindow(), dialog.SelectedLayout.Hkl);
                    LayoutSwitcher.ApplyToSystem(dialog.SelectedLayout.Hkl);
                }
            }
            finally
            {
                promptOpen = false;
                watcher.Paused = false;
                watcher.InvalidateCurrentDevice();
                // The Keyboards window, if open, is showing the state from before this assignment.
                RefreshMappingsFormIfOpen();
            }
        }

        /// <summary>Persists immediately, so a crash or a hard shutdown cannot lose the mappings.</summary>
        private void SaveConfig()
        {
            watcher.UpdateConfig(config);
            if (!ConfigStore.Save(config))
            {
                MessageBox.Show("Could not save the configuration to " + ConfigStore.FilePath,
                    "RightKeyboard", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void ApplyHookSetting()
        {
            if (config.FixFirstKeystroke)
            {
                hook ??= new LowLevelKeyboardHook(watcher.OnKey);
                if (!hook.Install())
                {
                    config.FixFirstKeystroke = false;
                    fixFirstKeystrokeItem.Checked = false;
                    MessageBox.Show(
                        "RightKeyboard could not install the keyboard hook, so the first keystroke after switching keyboards will still use the previous layout.",
                        "RightKeyboard", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            else
            {
                hook?.Uninstall();
            }

            watcher.InvalidateCurrentDevice();
        }

        #endregion

        #region Tray menu

        private void BuildTrayMenu()
        {
            var keyboardsItem = new ToolStripMenuItem("&Keyboards...", null, (sender, args) => ShowMappingsForm())
            {
                Font = new Font(trayMenu.Font, FontStyle.Bold)
            };

            fixFirstKeystrokeItem = new ToolStripMenuItem("Fix &first keystroke", null, (sender, args) =>
            {
                config.FixFirstKeystroke = !config.FixFirstKeystroke;
                fixFirstKeystrokeItem.Checked = config.FixFirstKeystroke;
                ApplyHookSetting();
                SaveConfig();
            })
            {
                Checked = config.FixFirstKeystroke,
                ToolTipText = "Intercept the keystroke that triggers a layout change and replay it once the new layout is active."
            };

            promptItem = new ToolStripMenuItem("&Ask about new keyboards", null, (sender, args) =>
            {
                config.PromptForUnknownDevices = !config.PromptForUnknownDevices;
                promptItem.Checked = config.PromptForUnknownDevices;
                SaveConfig();
            })
            {
                Checked = config.PromptForUnknownDevices
            };

            autostartItem = new ToolStripMenuItem("&Start with Windows", null, (sender, args) =>
            {
                Autostart.SetEnabled(!Autostart.IsEnabled);
                autostartItem.Checked = Autostart.IsEnabled;
            })
            {
                Checked = Autostart.IsEnabled
            };

            loggingItem = new ToolStripMenuItem("Enable &logging", null, (sender, args) =>
            {
                config.LoggingEnabled = !config.LoggingEnabled;
                loggingItem.Checked = config.LoggingEnabled;
                Log.Enabled = config.LoggingEnabled;
                SaveConfig();
            })
            {
                Checked = config.LoggingEnabled
            };

            trayMenu.Items.AddRange(new ToolStripItem[]
            {
                keyboardsItem,
                new ToolStripSeparator(),
                fixFirstKeystrokeItem,
                promptItem,
                autostartItem,
                loggingItem,
                new ToolStripMenuItem("&Open config folder", null, (sender, args) => OpenConfigFolder()),
                new ToolStripSeparator(),
                new ToolStripMenuItem("E&xit", null, (sender, args) => Close())
            });

            trayIcon.Icon = LoadTrayIcon();
            trayIcon.Text = "RightKeyboard";
            trayIcon.ContextMenuStrip = trayMenu;
            trayIcon.Visible = true;
            trayIcon.DoubleClick += (sender, args) => ShowMappingsForm();
        }

        private static Icon LoadTrayIcon()
        {
            try
            {
                return Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
            }
            catch (Exception)
            {
                return SystemIcons.Application;
            }
        }

        private void ShowMappingsForm()
        {
            if (mappingsForm != null && !mappingsForm.IsDisposed)
            {
                mappingsForm.Activate();
                return;
            }

            mappingsForm = new MappingsForm(config, registry, SaveConfig, ResetConfiguration);
            mappingsForm.FormClosed += (sender, args) => mappingsForm = null;
            mappingsForm.Show();
        }

        private void RefreshMappingsFormIfOpen()
        {
            if (mappingsForm is { IsDisposed: false, Visible: true })
            {
                mappingsForm.Reload();
            }
        }

        private void OpenConfigFolder()
        {
            try
            {
                System.IO.Directory.CreateDirectory(ConfigStore.DirectoryPath);
                Process.Start(new ProcessStartInfo(ConfigStore.DirectoryPath) { UseShellExecute = true });
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "RightKeyboard", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>
        /// Reached from the Keyboards window rather than the tray menu: it used to sit one slot above
        /// Exit, which is a mis-click away from destroying every mapping.
        /// </summary>
        public void ResetConfiguration()
        {
            if (MessageBox.Show(
                    "Forget every keyboard and its layout?" + Environment.NewLine + Environment.NewLine
                    + "The previous configuration is kept as config.backup.json.",
                    "RightKeyboard", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }

            config.Devices.Clear();
            promptedThisSession.Clear();
            SaveConfig();
            watcher.InvalidateCurrentDevice();
            RefreshMappingsFormIfOpen();
        }

        #endregion
    }
}
