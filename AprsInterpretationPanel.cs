using SDRSharp.PanView;
using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace SDRSharp.APRS
{
    public class AprsInterpretationPanel : UserControl
    {
        private readonly Panel _contentPanel;
        private readonly DoubleBufferedTableLayoutPanel _mainTableLayoutPanel;
        private readonly Label _instructionsLabel;
        private readonly Button _saveButton;
        private readonly Label _interpretedTextLabel;
        private string _interpretedText;

        public AprsInterpretationPanel()
        {
            _contentPanel = new Panel();
            _mainTableLayoutPanel = new DoubleBufferedTableLayoutPanel();
            _instructionsLabel = new Label();
            _saveButton = new Button();
            _interpretedTextLabel = new Label();

            _mainTableLayoutPanel.SuspendLayout();
            SuspendLayout();

            _instructionsLabel.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            _instructionsLabel.AutoSize = true;
            _instructionsLabel.Margin = new Padding(3);
            _instructionsLabel.Text = "Parsed APRS fields are shown below. Unsupported or compressed formats are shown as decoded information.";

            _saveButton.Anchor = AnchorStyles.Left;
            _saveButton.AutoSize = true;
            _saveButton.Dock = DockStyle.Top;
            _saveButton.Margin = new Padding(3);
            _saveButton.Text = "Save content...";
            _saveButton.Click += saveButton_Click;

            _interpretedTextLabel.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            _interpretedTextLabel.AutoSize = true;
            _interpretedTextLabel.Margin = new Padding(3);
            _interpretedTextLabel.Text = "No APRS packets yet.";

            _mainTableLayoutPanel.AutoSize = true;
            _mainTableLayoutPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _mainTableLayoutPanel.ColumnCount = 1;
            _mainTableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _mainTableLayoutPanel.Controls.Add(_instructionsLabel, 0, 0);
            _mainTableLayoutPanel.Controls.Add(_interpretedTextLabel, 0, 1);
            _mainTableLayoutPanel.Dock = DockStyle.Top;
            _mainTableLayoutPanel.Name = "mainTableLayoutPanel";
            _mainTableLayoutPanel.RowCount = 2;
            _mainTableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _mainTableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _contentPanel.AutoScroll = true;
            _contentPanel.Dock = DockStyle.Fill;
            _contentPanel.Name = "contentPanel";
            _contentPanel.Controls.Add(_mainTableLayoutPanel);
            _contentPanel.Resize += contentPanel_Resize;
            Controls.Add(_contentPanel);
            Controls.Add(_saveButton);

            AutoScaleMode = AutoScaleMode.None;
            Name = "AprsInterpretationPanel";
            Text = "APRS Details";
            Visible = false;
            Size = new Size(640, 360);

            _mainTableLayoutPanel.ResumeLayout(false);
            _mainTableLayoutPanel.PerformLayout();
            ResumeLayout(false);
            PerformLayout();
        }

        public void SetInterpretedText(string text)
        {
            if (_interpretedText != text)
            {
                _interpretedText = text;
                _interpretedTextLabel.Text = text.Length == 0 ? "No APRS packets yet." : text;
                _contentPanel.AutoScrollPosition = new Point(0, _interpretedTextLabel.Bottom);
            }
        }

        private void contentPanel_Resize(object sender, System.EventArgs e)
        {
            _mainTableLayoutPanel.Width = System.Math.Max(100, _contentPanel.ClientSize.Width - 3);
            _interpretedTextLabel.MaximumSize = new Size(System.Math.Max(100, _contentPanel.ClientSize.Width - 18), 0);
            _instructionsLabel.MaximumSize = new Size(System.Math.Max(100, _contentPanel.ClientSize.Width - 18), 0);
        }

        private void saveButton_Click(object sender, System.EventArgs e)
        {
            using (var dialog = new SaveFileDialog())
            {
                dialog.AddExtension = true;
                dialog.DefaultExt = "txt";
                dialog.Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*";
                dialog.FileName = "APRS-Details.txt";
                dialog.OverwritePrompt = true;

                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }

                try
                {
                    File.WriteAllText(dialog.FileName, _interpretedTextLabel.Text, new UTF8Encoding(false));
                }
                catch (IOException ex)
                {
                    MessageBox.Show(this, "Could not save APRS details: " + ex.Message, "Save APRS Details", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                catch (UnauthorizedAccessException ex)
                {
                    MessageBox.Show(this, "Could not save APRS details: " + ex.Message, "Save APRS Details", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        protected override void OnResize(System.EventArgs e)
        {
            base.OnResize(e);
            if (_contentPanel != null)
            {
                contentPanel_Resize(_contentPanel, System.EventArgs.Empty);
            }
        }
    }
}
