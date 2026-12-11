using SDRSharp.Common;
using SDRSharp.Radio;
using System.Text;
using System.Windows.Forms;

namespace SDRSharp.APRS
{
    public class AprsPlugin : ISharpPlugin, ICanLazyLoadGui, ISupportStatus, IExtendedNameProvider
    {
        private ISharpControl _control;
        private AprsProcessor _processor;
        private ProcessorPanel _configGui;
        private AprsOutputPanel _outputPanel;
        private AprsInterpretationPanel _interpretationPanel;
        private Timer _refreshTimer;
        private StringBuilder _decodedText;
        private StringBuilder _interpretedText;
        private byte[] _packetBuffer;

        public UserControl Gui
        {
            get
            {
                LoadGui();
                return _configGui;
            }
        }

        public bool IsActive => _processor.Enabled;

        public string DisplayName => "APRS Decoder";

        public string Category => SharpConstants.CategoryNameFFT;

        public string MenuItemName => "APRS Decoder";

        public void Initialize(ISharpControl control)
        {
            _control = control;
            _processor = new AprsProcessor();
            _processor.Enabled = Utils.GetBooleanSetting("plugin.aprs.enabled");
            _decodedText = new StringBuilder();
            _interpretedText = new StringBuilder();
            _packetBuffer = new byte[AprsProcessor.MaximumFrameLength];

            _control.RegisterStreamHook(_processor, ProcessorType.MonitorAF);

            _outputPanel = new AprsOutputPanel();
            _control.RegisterFrontControl(_outputPanel, PluginPosition.Bottom);
            _interpretationPanel = new AprsInterpretationPanel();
            _control.RegisterFrontControl(_interpretationPanel, PluginPosition.Bottom);

            _refreshTimer = new Timer();
            _refreshTimer.Interval = 500;
            _refreshTimer.Tick += refreshTimer_Tick;
            _refreshTimer.Enabled = _processor.Enabled;
        }

        public void Close()
        {
            Utils.SaveSetting("plugin.aprs.enabled", _processor.Enabled);
            _processor.Enabled = false;

            if (_refreshTimer != null)
            {
                _refreshTimer.Stop();
                _refreshTimer.Tick -= refreshTimer_Tick;
                _refreshTimer.Dispose();
                _refreshTimer = null;
            }

            _processor.Dispose();
        }

        public void LoadGui()
        {
            if (_configGui == null)
            {
                _configGui = new ProcessorPanel(_processor, _outputPanel, _interpretationPanel, processorEnabledChanged, tunePreset);
            }
        }

        private void tunePreset(long frequency)
        {
            _control.DetectorType = DetectorType.NFM;
            _control.FilterBandwidth = 12500;
            _control.Frequency = frequency;
        }

        private void processorEnabledChanged(bool enabled)
        {
            if (_refreshTimer != null)
            {
                _refreshTimer.Enabled = enabled || _processor.HasPendingPackets;
            }
        }

        private void refreshTimer_Tick(object sender, System.EventArgs e)
        {
            var textChanged = false;
            int packetLength;
            while (_processor.TryReadPacket(_packetBuffer, out packetLength))
            {
                var packet = AprsFrameFormatter.Format(_packetBuffer, packetLength);
                var interpretationPacket = AprsFrameFormatter.Format(_packetBuffer, packetLength, true);
                _decodedText.Append(packet);
                _decodedText.AppendLine();
                _interpretedText.Append(AprsInterpreter.Interpret(interpretationPacket));
                _interpretedText.AppendLine();
                _interpretedText.AppendLine();
                textChanged = true;
            }

            if (_decodedText.Length > 12000)
            {
                var removeLength = _decodedText.Length - 9000;
                var newline = _decodedText.ToString(removeLength, _decodedText.Length - removeLength).IndexOf('\n');
                _decodedText.Remove(0, newline < 0 ? removeLength : removeLength + newline + 1);
                textChanged = true;
            }
            if (_interpretedText.Length > 12000)
            {
                var removeLength = _interpretedText.Length - 9000;
                var newline = _interpretedText.ToString(removeLength, _interpretedText.Length - removeLength).IndexOf('\n');
                _interpretedText.Remove(0, newline < 0 ? removeLength : removeLength + newline + 1);
                textChanged = true;
            }

            if (textChanged)
            {
                _outputPanel.SetDecodedText(_decodedText.ToString());
                _interpretationPanel.SetInterpretedText(_interpretedText.ToString());
            }

            if (!_processor.Enabled)
            {
                _outputPanel.SetStatus(_processor.Failure == null ? "Decoder disabled." : "Decoder stopped: " + _processor.Failure);
                if (!_processor.HasPendingPackets)
                {
                    _refreshTimer.Enabled = false;
                }
            }
            else if (!_control.IsPlaying)
            {
                _outputPanel.SetStatus("Waiting for the SDR# audio stream.");
            }
            else if (_processor.SampleRate < AprsProcessor.MinimumSampleRate)
            {
                _outputPanel.SetStatus("Audio sample rate is too low for 1200-baud APRS.");
            }
            else if (_control.DetectorType != DetectorType.NFM)
            {
                _outputPanel.SetStatus("Select NFM and tune an APRS channel.");
            }
            else
            {
                var status = _processor.SignalDetected ? "AFSK tone energy detected." : "No AFSK tone energy detected.";
                status += " Flags: " + _processor.DetectedFlagCount + ". Closed: " + _processor.ClosedFrameCount + ". Unaligned: " + _processor.UnalignedFrameCount + ". Short: " + _processor.ShortFrameCount + ". FCS-valid: " + _processor.ValidFcsFrameCount + ". FCS-fail: " + _processor.FcsFailureCount + ". Last: " + _processor.LastFrameLength + " bytes/" + _processor.LastFrameBitCount + " bits, CRC 0x" + _processor.LastFrameCrc.ToString("X4") + ". Non-APRS UI: " + _processor.NonAprsFrameCount + ". APRS packets: " + _processor.DecodedPacketCount + ".";
                if (_processor.DroppedAudioBlocks > 0)
                {
                    status += " Dropped audio blocks: " + _processor.DroppedAudioBlocks + ".";
                }
                if (_processor.DroppedPackets > 0)
                {
                    status += " Dropped displayed packets: " + _processor.DroppedPackets + ".";
                }
                _outputPanel.SetStatus(status);
            }
        }
    }
}
