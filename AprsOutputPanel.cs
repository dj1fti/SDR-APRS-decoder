using SDRSharp.PanView;
using System.Drawing;
using System.Windows.Forms;

namespace SDRSharp.APRS
{
    public class AprsOutputPanel : UserControl
    {
        private readonly DoubleBufferedTableLayoutPanel _mainTableLayoutPanel;
        private readonly Label _statusLabel;
        private readonly Label _decodedTextLabel;
        private string _decodedText;
        private string _status;

        public AprsOutputPanel()
        {
            _mainTableLayoutPanel = new DoubleBufferedTableLayoutPanel();
            _statusLabel = new Label();
            _decodedTextLabel = new Label();

            _mainTableLayoutPanel.SuspendLayout();
            SuspendLayout();

            _statusLabel.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            _statusLabel.AutoSize = true;
            _statusLabel.Margin = new Padding(3);
            _statusLabel.Text = "Decoder disabled.";

            _decodedTextLabel.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            _decodedTextLabel.AutoSize = true;
            _decodedTextLabel.Margin = new Padding(3);
            _decodedTextLabel.Text = "No APRS packets decoded yet.";

            _mainTableLayoutPanel.AutoSize = true;
            _mainTableLayoutPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _mainTableLayoutPanel.ColumnCount = 1;
            _mainTableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _mainTableLayoutPanel.Controls.Add(_statusLabel, 0, 0);
            _mainTableLayoutPanel.Controls.Add(_decodedTextLabel, 0, 1);
            _mainTableLayoutPanel.Dock = DockStyle.Top;
            _mainTableLayoutPanel.Name = "mainTableLayoutPanel";
            _mainTableLayoutPanel.RowCount = 2;
            _mainTableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _mainTableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(_mainTableLayoutPanel);

            AutoScaleMode = AutoScaleMode.None;
            AutoScroll = true;
            Name = "AprsOutputPanel";
            Text = "APRS Packets";
            Visible = false;
            Size = new Size(640, 360);

            _mainTableLayoutPanel.ResumeLayout(false);
            _mainTableLayoutPanel.PerformLayout();
            ResumeLayout(false);
            PerformLayout();
        }

        public void SetDecodedText(string text)
        {
            if (_decodedText != text)
            {
                _decodedText = text;
                _decodedTextLabel.Text = text.Length == 0 ? "No APRS packets decoded yet." : text;
                AutoScrollPosition = new Point(0, _decodedTextLabel.Bottom);
            }
        }

        public void SetStatus(string status)
        {
            if (_status != status)
            {
                _status = status;
                _statusLabel.Text = status;
            }
        }

        protected override void OnResize(System.EventArgs e)
        {
            base.OnResize(e);
            if (_mainTableLayoutPanel != null)
            {
                _mainTableLayoutPanel.Width = System.Math.Max(100, ClientSize.Width - 3);
                _decodedTextLabel.MaximumSize = new Size(System.Math.Max(100, ClientSize.Width - 18), 0);
                _statusLabel.MaximumSize = new Size(System.Math.Max(100, ClientSize.Width - 18), 0);
            }
        }
    }
}
