using SDRSharp.PanView;
using System;
using System.Drawing;
using System.Windows.Forms;

namespace SDRSharp.APRS
{
    public class ProcessorPanel : UserControl
    {
        private readonly AprsProcessor _processor;
        private readonly AprsOutputPanel _outputPanel;
        private readonly AprsInterpretationPanel _interpretationPanel;
        private readonly Action<bool> _processorEnabledChanged;
        private readonly Action<long> _tunePreset;
        private readonly DoubleBufferedTableLayoutPanel _mainTableLayoutPanel;
        private readonly FlowLayoutPanel _presetButtonsPanel;
        private readonly CheckBox _enableCheckBox;
        private readonly CheckBox _showOutputCheckBox;
        private readonly CheckBox _showInterpretationCheckBox;
        private readonly Label _instructionsLabel;

        public ProcessorPanel(AprsProcessor processor, AprsOutputPanel outputPanel, AprsInterpretationPanel interpretationPanel, Action<bool> processorEnabledChanged, Action<long> tunePreset)
        {
            _processor = processor;
            _outputPanel = outputPanel;
            _interpretationPanel = interpretationPanel;
            _processorEnabledChanged = processorEnabledChanged;
            _tunePreset = tunePreset;

            _mainTableLayoutPanel = new DoubleBufferedTableLayoutPanel();
            _presetButtonsPanel = new FlowLayoutPanel();
            _enableCheckBox = new CheckBox();
            _showOutputCheckBox = new CheckBox();
            _showInterpretationCheckBox = new CheckBox();
            _instructionsLabel = new Label();

            _mainTableLayoutPanel.SuspendLayout();
            SuspendLayout();

            _enableCheckBox.Anchor = AnchorStyles.Left;
            _enableCheckBox.AutoSize = true;
            _enableCheckBox.Margin = new Padding(3);
            _enableCheckBox.Text = "Enabled";
            _enableCheckBox.CheckedChanged += enableCheckBox_CheckedChanged;

            _showOutputCheckBox.Anchor = AnchorStyles.Left;
            _showOutputCheckBox.AutoSize = true;
            _showOutputCheckBox.Margin = new Padding(3);
            _showOutputCheckBox.Text = "Show decoded packets";
            _showOutputCheckBox.CheckedChanged += showOutputCheckBox_CheckedChanged;

            _showInterpretationCheckBox.Anchor = AnchorStyles.Left;
            _showInterpretationCheckBox.AutoSize = true;
            _showInterpretationCheckBox.Margin = new Padding(3);
            _showInterpretationCheckBox.Text = "Show interpreted text";
            _showInterpretationCheckBox.CheckedChanged += showInterpretationCheckBox_CheckedChanged;

            _instructionsLabel.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            _instructionsLabel.AutoSize = true;
            _instructionsLabel.Margin = new Padding(3);
            _instructionsLabel.Text = "Choose an APRS region preset or tune manually. Presets select NFM with a 12.5 kHz filter.";

            _presetButtonsPanel.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            _presetButtonsPanel.AutoSize = true;
            _presetButtonsPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _presetButtonsPanel.Margin = new Padding(3);
            _presetButtonsPanel.Name = "presetButtonsPanel";
            AddPresetButton("Region 1", 144800000);
            AddPresetButton("Region 2", 144390000);
            AddPresetButton("Japan", 144690000);
            AddPresetButton("Australia", 155175000);
            AddPresetButton("New Zealand", 144575000);
            AddPresetButton("ISS", 145825000);

            _mainTableLayoutPanel.AutoSize = true;
            _mainTableLayoutPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _mainTableLayoutPanel.ColumnCount = 2;
            _mainTableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _mainTableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _mainTableLayoutPanel.Controls.Add(_enableCheckBox, 0, 0);
            _mainTableLayoutPanel.Controls.Add(_showOutputCheckBox, 1, 0);
            _mainTableLayoutPanel.Controls.Add(_showInterpretationCheckBox, 0, 1);
            _mainTableLayoutPanel.Controls.Add(_presetButtonsPanel, 0, 2);
            _mainTableLayoutPanel.SetColumnSpan(_presetButtonsPanel, 2);
            _mainTableLayoutPanel.Controls.Add(_instructionsLabel, 0, 3);
            _mainTableLayoutPanel.SetColumnSpan(_instructionsLabel, 2);
            _mainTableLayoutPanel.Dock = DockStyle.Top;
            _mainTableLayoutPanel.Name = "mainTableLayoutPanel";
            _mainTableLayoutPanel.RowCount = 4;
            _mainTableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _mainTableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _mainTableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _mainTableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(_mainTableLayoutPanel);

            AutoScaleMode = AutoScaleMode.None;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            MinimumSize = new Size(320, 70);
            Name = "ProcessorPanel";
            Size = new Size(480, 80);

            _enableCheckBox.Checked = _processor.Enabled;
            _showOutputCheckBox.Checked = _outputPanel.Visible;
            _showInterpretationCheckBox.Checked = _interpretationPanel.Visible;
            _outputPanel.VisibleChanged += outputPanel_VisibleChanged;
            _interpretationPanel.VisibleChanged += interpretationPanel_VisibleChanged;
            enableCheckBox_CheckedChanged(null, EventArgs.Empty);
            showOutputCheckBox_CheckedChanged(null, EventArgs.Empty);
            showInterpretationCheckBox_CheckedChanged(null, EventArgs.Empty);

            _mainTableLayoutPanel.ResumeLayout(false);
            _mainTableLayoutPanel.PerformLayout();
            ResumeLayout(false);
            PerformLayout();
        }

        private void AddPresetButton(string name, long frequency)
        {
            var button = new Button();
            button.AutoSize = true;
            button.Margin = new Padding(3);
            button.Text = name;
            button.Click += (sender, e) => _tunePreset(frequency);
            _presetButtonsPanel.Controls.Add(button);
        }

        private void enableCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            _processor.Enabled = _enableCheckBox.Checked;
            _processorEnabledChanged(_processor.Enabled);
        }

        private void showOutputCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            _outputPanel.Visible = _showOutputCheckBox.Checked;
        }

        private void showInterpretationCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            _interpretationPanel.Visible = _showInterpretationCheckBox.Checked;
        }

        private void outputPanel_VisibleChanged(object sender, EventArgs e)
        {
            if (_showOutputCheckBox.Checked != _outputPanel.Visible)
            {
                _showOutputCheckBox.Checked = _outputPanel.Visible;
            }
        }

        private void interpretationPanel_VisibleChanged(object sender, EventArgs e)
        {
            if (_showInterpretationCheckBox.Checked != _interpretationPanel.Visible)
            {
                _showInterpretationCheckBox.Checked = _interpretationPanel.Visible;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _outputPanel.VisibleChanged -= outputPanel_VisibleChanged;
                _interpretationPanel.VisibleChanged -= interpretationPanel_VisibleChanged;
            }
            base.Dispose(disposing);
        }
    }
}
