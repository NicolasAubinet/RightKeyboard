using System.Drawing;
using System.Windows.Forms;

namespace RightKeyboard.Ui
{
    /// <summary>Single line input dialog, since WinForms has no built-in one.</summary>
    public static class TextPrompt
    {
        /// <summary>Returns the entered text, or null when cancelled.</summary>
        public static string Show(IWin32Window owner, string prompt, string initialValue)
        {
            using var form = new Form
            {
                Text = "RightKeyboard",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
                ClientSize = new Size(360, 110)
            };

            var label = new Label { Text = prompt, Location = new Point(12, 12), Size = new Size(336, 20) };
            var textBox = new TextBox { Text = initialValue ?? string.Empty, Location = new Point(12, 36), Size = new Size(336, 23) };
            var okButton = new Button { Text = "OK", Location = new Point(192, 72), Size = new Size(75, 25), DialogResult = DialogResult.OK };
            var cancelButton = new Button { Text = "Cancel", Location = new Point(273, 72), Size = new Size(75, 25), DialogResult = DialogResult.Cancel };

            form.Controls.AddRange(new Control[] { label, textBox, okButton, cancelButton });
            form.AcceptButton = okButton;
            form.CancelButton = cancelButton;

            textBox.SelectAll();
            return form.ShowDialog(owner) == DialogResult.OK ? textBox.Text.Trim() : null;
        }
    }
}
