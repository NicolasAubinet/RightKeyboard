using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using RightKeyboard.Input;

namespace RightKeyboard.Ui
{
    /// <summary>
    /// Asks which layout belongs to a keyboard. Unlike v1 it names the keyboard and can be
    /// dismissed, so an unrecognized device does not trap the user in a modal loop.
    /// </summary>
    public sealed class LayoutSelectionDialog : Form
    {
        private readonly ListBox layoutList = new ListBox();
        private readonly Button okButton = new Button();
        private readonly Button ignoreButton = new Button();

        /// <summary>KeyboardLayout the user picked, null when the dialog was dismissed.</summary>
        public KeyboardLayout SelectedLayout { get; private set; }

        /// <summary>True when the user asked never to be prompted for this keyboard again.</summary>
        public bool Ignored { get; private set; }

        public LayoutSelectionDialog(string deviceDescription, IReadOnlyList<KeyboardLayout> layouts, KeyboardLayout preselected)
        {
            Text = "RightKeyboard";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            ClientSize = new Size(400, 290);

            var prompt = new Label
            {
                Text = "Which layout does this keyboard use?",
                Location = new Point(12, 12),
                Size = new Size(376, 20),
                Font = new Font(Font, FontStyle.Bold)
            };

            var deviceLabel = new Label
            {
                Text = deviceDescription,
                Location = new Point(12, 34),
                Size = new Size(376, 34),
                AutoEllipsis = true
            };

            layoutList.Location = new Point(12, 74);
            layoutList.Size = new Size(376, 170);
            layoutList.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            layoutList.IntegralHeight = false;
            layoutList.DoubleClick += (sender, args) => Accept();
            layoutList.SelectedIndexChanged += (sender, args) => okButton.Enabled = layoutList.SelectedItem != null;

            foreach (KeyboardLayout layout in layouts)
            {
                layoutList.Items.Add(layout);
                if (preselected != null && layout.Hkl == preselected.Hkl)
                {
                    layoutList.SelectedIndex = layoutList.Items.Count - 1;
                }
            }

            ignoreButton.Text = "Never for this one";
            ignoreButton.Location = new Point(12, 254);
            ignoreButton.Size = new Size(130, 25);
            ignoreButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            ignoreButton.Click += (sender, args) =>
            {
                Ignored = true;
                DialogResult = DialogResult.Cancel;
                Close();
            };

            var cancelButton = new Button
            {
                Text = "Later",
                Location = new Point(232, 254),
                Size = new Size(75, 25),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
                DialogResult = DialogResult.Cancel
            };

            okButton.Text = "OK";
            okButton.Location = new Point(313, 254);
            okButton.Size = new Size(75, 25);
            okButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            okButton.Enabled = layoutList.SelectedItem != null;
            okButton.Click += (sender, args) => Accept();

            Controls.AddRange(new Control[] { prompt, deviceLabel, layoutList, ignoreButton, cancelButton, okButton });
            AcceptButton = okButton;
            CancelButton = cancelButton;
        }

        private void Accept()
        {
            if (layoutList.SelectedItem is not KeyboardLayout layout)
            {
                return;
            }
            SelectedLayout = layout;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
