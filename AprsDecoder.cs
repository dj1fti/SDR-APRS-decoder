using System;
using System.Text;

namespace SDRSharp.APRS
{
    public sealed class AprsDecoder
    {
        private const int BaudRate = 1200;
        private const int MaximumAddressCount = 10;
        private const int MaximumFrameLength = AprsProcessor.MaximumFrameLength;
        private const byte Flag = 0x7E;
        private readonly byte[] _frame = new byte[MaximumFrameLength];
        private readonly Action<byte[], int> _frameDecoded;
        private double _sampleRate;
        private double _samplesPerBit;
        private double _clockPhase;
        private double _markCosine;
        private double _markSine;
        private double _spaceCosine;
        private double _spaceSine;
        private double _markRotationCosine;
        private double _markRotationSine;
        private double _spaceRotationCosine;
        private double _spaceRotationSine;
        private double _filterAlpha;
        private double _energyAlpha;
        private double _markInPhase;
        private double _markQuadrature;
        private double _spaceInPhase;
        private double _spaceQuadrature;
        private double _smoothedMarkEnergy;
        private double _smoothedSpaceEnergy;
        private double _smoothedPower;
        private volatile bool _signalDetected;
        private volatile int _flagCount;
        private volatile int _closedFrameCount;
        private volatile int _validFcsFrameCount;
        private volatile int _nonAprsFrameCount;
        private volatile int _fcsFailureCount;
        private volatile int _unalignedFrameCount;
        private volatile int _shortFrameCount;
        private volatile int _lastFrameLength;
        private volatile int _lastFrameBitCount;
        private volatile int _lastFrameCrc;
        private bool _toneMark;
        private bool _hasTone;
        private bool _hasLastBitTone;
        private bool _lastBitTone;
        private byte _bitHistory;
        private int _bitsSinceFlag;
        private bool _frameActive;
        private int _onesInRow;
        private byte _currentByte;
        private int _bitsInByte;
        private int _frameLength;

        public AprsDecoder(Action<byte[], int> frameDecoded)
        {
            _frameDecoded = frameDecoded;
        }

        public bool SignalDetected => _signalDetected;

        public int FlagCount => _flagCount;

        public int ClosedFrameCount => _closedFrameCount;

        public int ValidFcsFrameCount => _validFcsFrameCount;

        public int NonAprsFrameCount => _nonAprsFrameCount;

        public int FcsFailureCount => _fcsFailureCount;

        public int UnalignedFrameCount => _unalignedFrameCount;

        public int ShortFrameCount => _shortFrameCount;

        public int LastFrameLength => _lastFrameLength;

        public int LastFrameBitCount => _lastFrameBitCount;

        public int LastFrameCrc => _lastFrameCrc;

        public void Reset(double sampleRate)
        {
            _sampleRate = sampleRate;
            _samplesPerBit = sampleRate / BaudRate;
            _clockPhase = 0;
            _markCosine = 1.0;
            _markSine = 0.0;
            _spaceCosine = 1.0;
            _spaceSine = 0.0;
            _markInPhase = 0;
            _markQuadrature = 0;
            _spaceInPhase = 0;
            _spaceQuadrature = 0;
            _smoothedMarkEnergy = 0;
            _smoothedSpaceEnergy = 0;
            _smoothedPower = 0;
            _signalDetected = false;
            _flagCount = 0;
            _closedFrameCount = 0;
            _validFcsFrameCount = 0;
            _nonAprsFrameCount = 0;
            _fcsFailureCount = 0;
            _unalignedFrameCount = 0;
            _shortFrameCount = 0;
            _lastFrameLength = 0;
            _lastFrameBitCount = 0;
            _lastFrameCrc = 0;
            _toneMark = false;
            _hasTone = false;
            _hasLastBitTone = false;
            _bitHistory = 0;
            _bitsSinceFlag = 0;
            _frameActive = false;
            _onesInRow = 0;
            _currentByte = 0;
            _bitsInByte = 0;
            _frameLength = 0;

            if (sampleRate >= AprsProcessor.MinimumSampleRate)
            {
                var markStep = 2.0 * Math.PI * 1200.0 / sampleRate;
                var spaceStep = 2.0 * Math.PI * 2200.0 / sampleRate;
                _markRotationCosine = Math.Cos(markStep);
                _markRotationSine = Math.Sin(markStep);
                _spaceRotationCosine = Math.Cos(spaceStep);
                _spaceRotationSine = Math.Sin(spaceStep);
                _filterAlpha = 1.0 - Math.Exp(-2.0 * Math.PI * 400.0 / sampleRate);
                _energyAlpha = 1.0 - Math.Exp(-2.0 * Math.PI * 1000.0 / sampleRate);
            }
            else
            {
                _filterAlpha = 0;
                _energyAlpha = 0;
                _markRotationCosine = 1.0;
                _markRotationSine = 0.0;
                _spaceRotationCosine = 1.0;
                _spaceRotationSine = 0.0;
            }
        }

        public void ProcessSample(float sample)
        {
            if (_sampleRate < AprsProcessor.MinimumSampleRate)
            {
                return;
            }

            var markInPhase = sample * _markCosine;
            var markQuadrature = sample * _markSine;
            var spaceInPhase = sample * _spaceCosine;
            var spaceQuadrature = sample * _spaceSine;
            _markInPhase += _filterAlpha * (markInPhase - _markInPhase);
            _markQuadrature += _filterAlpha * (markQuadrature - _markQuadrature);
            _spaceInPhase += _filterAlpha * (spaceInPhase - _spaceInPhase);
            _spaceQuadrature += _filterAlpha * (spaceQuadrature - _spaceQuadrature);

            var nextMarkCosine = _markCosine * _markRotationCosine - _markSine * _markRotationSine;
            _markSine = _markSine * _markRotationCosine + _markCosine * _markRotationSine;
            _markCosine = nextMarkCosine;
            var nextSpaceCosine = _spaceCosine * _spaceRotationCosine - _spaceSine * _spaceRotationSine;
            _spaceSine = _spaceSine * _spaceRotationCosine + _spaceCosine * _spaceRotationSine;
            _spaceCosine = nextSpaceCosine;

            var markEnergy = _markInPhase * _markInPhase + _markQuadrature * _markQuadrature;
            var spaceEnergy = _spaceInPhase * _spaceInPhase + _spaceQuadrature * _spaceQuadrature;
            var power = sample * sample;
            _smoothedMarkEnergy += _energyAlpha * (markEnergy - _smoothedMarkEnergy);
            _smoothedSpaceEnergy += _energyAlpha * (spaceEnergy - _smoothedSpaceEnergy);
            _smoothedPower += _energyAlpha * (power - _smoothedPower);

            var totalToneEnergy = _smoothedMarkEnergy + _smoothedSpaceEnergy;
            var dominantToneEnergy = _smoothedMarkEnergy > _smoothedSpaceEnergy ? _smoothedMarkEnergy : _smoothedSpaceEnergy;
            if (totalToneEnergy > _smoothedPower * 0.02 && _smoothedPower > 0.000000000001 && dominantToneEnergy > totalToneEnergy * 0.58)
            {
                var toneMark = _smoothedMarkEnergy > _smoothedSpaceEnergy;
                _signalDetected = true;
                if (!_hasTone)
                {
                    _toneMark = toneMark;
                    _hasTone = true;
                }
                else if (_toneMark != toneMark)
                {
                    var phaseError = _clockPhase > 0.5 ? _clockPhase - 1.0 : _clockPhase;
                    if (phaseError < -0.5)
                    {
                        phaseError += 1.0;
                    }
                    _clockPhase -= phaseError * 0.12;
                    if (_clockPhase < -0.5)
                    {
                        _clockPhase += 1.0;
                    }
                    else if (_clockPhase >= 0.5)
                    {
                        _clockPhase -= 1.0;
                    }
                    _toneMark = toneMark;
                }
            }

            _clockPhase += 1.0 / _samplesPerBit;
            if (_clockPhase >= 0.5)
            {
                _clockPhase -= 1.0;
                if (_hasTone)
                {
                    var toneMark = _toneMark;
                    if (_hasLastBitTone)
                    {
                        ProcessBit(toneMark == _lastBitTone);
                    }
                    _lastBitTone = toneMark;
                    _hasLastBitTone = true;
                }
            }
        }

        private void ProcessBit(bool bit)
        {
            var pendingBit = (_bitHistory & 1) != 0;
            _bitHistory = (byte)((_bitHistory >> 1) | (bit ? 0x80 : 0));
            if (_bitHistory == Flag)
            {
                if (_flagCount < int.MaxValue)
                {
                    _flagCount++;
                }
                if (_frameActive)
                {
                    AddFrameBit(pendingBit);
                    FinishFrame();
                }
                _frameActive = true;
                _frameLength = 0;
                _bitsInByte = 0;
                _currentByte = 0;
                _onesInRow = 0;
                _bitsSinceFlag = 8;
                return;
            }

            if (!_frameActive)
            {
                return;
            }

            if (_bitsSinceFlag > 0)
            {
                _bitsSinceFlag--;
            }
            else
            {
                AddFrameBit(pendingBit);
            }
        }

        private void AddFrameBit(bool bit)
        {
            if (_onesInRow == 5)
            {
                if (bit)
                {
                    _frameActive = false;
                    return;
                }
                _onesInRow = 0;
                return;
            }

            if (bit)
            {
                _currentByte |= (byte)(1 << _bitsInByte);
                _onesInRow++;
            }
            else
            {
                _onesInRow = 0;
            }

            _bitsInByte++;
            if (_bitsInByte >= 8)
            {
                if (_frameLength >= MaximumFrameLength)
                {
                    _frameActive = false;
                    return;
                }

                _frame[_frameLength] = _currentByte;
                _frameLength++;
                _currentByte = 0;
                _bitsInByte = 0;
            }
        }

        private void FinishFrame()
        {
            if (_closedFrameCount < int.MaxValue)
            {
                _closedFrameCount++;
            }
            _lastFrameLength = _frameLength;
            _lastFrameBitCount = _bitsInByte;
            if (_bitsInByte != 0)
            {
                if (_unalignedFrameCount < int.MaxValue)
                {
                    _unalignedFrameCount++;
                }
                return;
            }
            if (_frameLength < 18)
            {
                if (_shortFrameCount < int.MaxValue)
                {
                    _shortFrameCount++;
                }
                return;
            }
            _lastFrameCrc = CalculateFcs();
            if (_lastFrameCrc != 0xF0B8)
            {
                if (_fcsFailureCount < int.MaxValue)
                {
                    _fcsFailureCount++;
                }
                return;
            }
            if (_validFcsFrameCount < int.MaxValue)
            {
                _validFcsFrameCount++;
            }
            if (!IsAprsUiFrame())
            {
                if (_nonAprsFrameCount < int.MaxValue)
                {
                    _nonAprsFrameCount++;
                }
                return;
            }

            _frameDecoded(_frame, _frameLength);
        }

        private int CalculateFcs()
        {
            var crc = 0xFFFF;
            for (var i = 0; i < _frameLength; i++)
            {
                crc ^= _frame[i];
                for (var bit = 0; bit < 8; bit++)
                {
                    if ((crc & 1) != 0)
                    {
                        crc = (crc >> 1) ^ 0x8408;
                    }
                    else
                    {
                        crc >>= 1;
                    }
                }
            }
            return crc;
        }

        private bool IsAprsUiFrame()
        {
            var frameEnd = _frameLength - 2;
            var position = 0;
            var addressCount = 0;
            var addressesComplete = false;

            while (addressCount < MaximumAddressCount && position + 7 <= frameEnd)
            {
                var isLastAddress = (_frame[position + 6] & 1) != 0;
                position += 7;
                addressCount++;
                if (isLastAddress)
                {
                    addressesComplete = true;
                    break;
                }
            }

            if (!addressesComplete || addressCount < 2 || position + 2 > frameEnd)
            {
                return false;
            }

            var control = _frame[position];
            var pid = _frame[position + 1];
            return (control & 0xEF) == 0x03 && pid == 0xF0;
        }
    }

    public static class AprsFrameFormatter
    {
        private const int MaximumAddressCount = 10;

        public static string Format(byte[] frame, int frameLength)
        {
            return Format(frame, frameLength, false);
        }

        public static string Format(byte[] frame, int frameLength, bool preserveMicEEncoding)
        {
            var frameEnd = frameLength - 2;
            var position = 0;
            var addressCount = 0;
            var addressesComplete = false;
            var addressText = new StringBuilder();
            var sourceText = new StringBuilder();
            var destinationText = new StringBuilder();

            while (addressCount < MaximumAddressCount && position + 7 <= frameEnd)
            {
                var address = new StringBuilder();
                for (var i = 0; i < 6; i++)
                {
                    var character = (char)(frame[position + i] >> 1);
                    if (character != ' ')
                    {
                        address.Append(character);
                    }
                }
                var ssid = (frame[position + 6] >> 1) & 0x0F;
                if (ssid != 0)
                {
                    address.Append('-');
                    address.Append(ssid);
                }

                if (addressCount == 0)
                {
                    destinationText.Append(address);
                }
                else if (addressCount == 1)
                {
                    sourceText.Append(address);
                }
                else
                {
                    addressText.Append(',');
                    addressText.Append(address);
                    if ((frame[position + 6] & 0x80) != 0)
                    {
                        addressText.Append('*');
                    }
                }

                var isLastAddress = (frame[position + 6] & 1) != 0;
                position += 7;
                addressCount++;
                if (isLastAddress)
                {
                    addressesComplete = true;
                    break;
                }
            }

            if (!addressesComplete || addressCount < 2 || position + 2 > frameEnd)
            {
                return "Invalid AX.25 address fields.";
            }

            var payloadPosition = position + 2;
            var isMicE = preserveMicEEncoding && payloadPosition < frameEnd && (frame[payloadPosition] == '\'' || frame[payloadPosition] == '`');
            var packet = new StringBuilder();
            packet.Append(sourceText);
            packet.Append('>');
            packet.Append(destinationText);
            if (addressText.Length > 0)
            {
                packet.Append(addressText);
            }
            packet.Append(':');

            for (var i = payloadPosition; i < frameEnd; i++)
            {
                var value = frame[i];
                if (isMicE && i > payloadPosition && i <= payloadPosition + 6)
                {
                    packet.Append((char)value);
                }
                else
                {
                    packet.Append(value >= 32 && value <= 126 ? (char)value : '.');
                }
            }

            return packet.ToString();
        }
    }
}
