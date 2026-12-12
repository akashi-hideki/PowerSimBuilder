// ComponentEdit/RegisterSubsystemDialog.cs
using System;
using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace PowerSimBuilder
{
    public sealed class RegisterSubsystemDialog : Form
    {
        private readonly TextBox _nameBox;
        private readonly TextBox _descBox;
        private readonly Label   _warnLabel;
        private readonly string  _userComponentsRoot;

        public string SubsystemName { get; private set; } = "";
        public string Description   { get; private set; } = "";

        public RegisterSubsystemDialog(string userComponentsRoot)
        {
            _userComponentsRoot = userComponentsRoot;

            Text = I18n.T("Dialog.RegisterSubsystem.Title");
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false; MaximizeBox = false;
            ClientSize = new Size(420, 170);
            Font = new Font("Yu Gothic UI", 9F);

            var lblName = new Label { Text = I18n.T("Dialog.RegisterSubsystem.NameLabel"), Location = new Point(15, 20), AutoSize = true };
            _nameBox = new TextBox { Location = new Point(100, 18), Width = 290, MaxLength = 64 };

            var lblDesc = new Label { Text = I18n.T("Dialog.RegisterSubsystem.DescLabel"), Location = new Point(15, 55), AutoSize = true };
            _descBox = new TextBox { Location = new Point(100, 53), Width = 290 };

            _warnLabel = new Label
            {
                Location = new Point(100, 80), Width = 290, Height = 20,
                ForeColor = Color.Firebrick, AutoSize = false, Text = ""
            };

            var ok = new Button
            {
                Text = I18n.T("Dialog.RegisterSubsystem.OkButton"), DialogResult = DialogResult.None,
                Location = new Point(220, 120), Width = 80, Height = 30
            };
            var cancel = new Button
            {
                Text = I18n.T("Dialog.RegisterSubsystem.CancelButton"), DialogResult = DialogResult.Cancel,
                Location = new Point(310, 120), Width = 80, Height = 30
            };

            ok.Click += (_, __) =>
            {
                var name = _nameBox.Text.Trim();
                if (!Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]*$"))
                {
                    _warnLabel.Text = I18n.T("Dialog.RegisterSubsystem.InvalidName");
                    return;
                }
                var target = Path.Combine(_userComponentsRoot, name);
                if (Directory.Exists(target) &&
                    Directory.EnumerateFileSystemEntries(target).GetEnumerator().MoveNext())
                {
                    var r = MessageBox.Show(this,
                        string.Format(
                            I18n.T("Dialog.RegisterSubsystem.OverwriteConfirm"),
                            name, target),
                        I18n.T("Dialog.RegisterSubsystem.OverwriteTitle"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (r != DialogResult.Yes) return;
                }
                SubsystemName = name;
                Description = _descBox.Text.Trim();
                DialogResult = DialogResult.OK;
                Close();
            };

            Controls.AddRange(new Control[] {
                lblName, _nameBox, lblDesc, _descBox, _warnLabel, ok, cancel });
            AcceptButton = ok;
            CancelButton = cancel;
        }
    }
}