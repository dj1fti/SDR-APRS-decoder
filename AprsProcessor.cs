using SDRSharp.Radio;
using System;
using System.Threading;

namespace SDRSharp.APRS
{
    public unsafe class AprsProcessor : IRealProcessor, IDisposable
    {
        public const int MaximumFrameLength = 330;
        public const double MinimumSampleRate = 8000.0;
        private const int BlockLength = 2048;
        private const int SlotCount = 8;
        private const int PacketSlotCount = 32;

        private readonly float[] _inputBlock = new float[BlockLength];
        private readonly PacketResult[] _packetResults = new PacketResult[PacketSlotCount];
        private readonly AprsDecoder _decoder;
        private volatile bool _enabled;
        private volatile string _failure;
        private double _sampleRate;
        private volatile int _resultWriteIndex;
        private volatile int _resultReadIndex;
        private volatile int _decodedPacketCount;
        private volatile int _droppedAudioBlocks;
        private volatile int _droppedPackets;
        private volatile bool _discontinuityPending;
        private FloatCircularBuffer _ring;
        private Thread _workerThread;
        private int _blockPosition;
        private bool _blockHasDiscontinuity;

        public AprsProcessor()
        {
            for (var i = 0; i < PacketSlotCount; i++)
            {
                _packetResults[i] = new PacketResult();
            }
            _decoder = new AprsDecoder(OnFrameDecoded);
        }

        public double SampleRate
        {
            get { return Interlocked.CompareExchange(ref _sampleRate, 0.0, 0.0); }
            set
            {
                Interlocked.Exchange(ref _sampleRate, value);
                _discontinuityPending = true;
            }
        }

        public bool Enabled
        {
            get { return _enabled; }
            set
            {
                if (value)
                {
                    if (!_enabled)
                    {
                        Start();
                        _enabled = true;
                    }
                }
                else
                {
                    _enabled = false;
                    if (_workerThread != null)
                    {
                        Stop();
                    }
                }
            }
        }

        public string Failure => _failure;

        public int DecodedPacketCount => _decodedPacketCount;

        public int DetectedFlagCount => _decoder.FlagCount;

        public int ClosedFrameCount => _decoder.ClosedFrameCount;

        public int ValidFcsFrameCount => _decoder.ValidFcsFrameCount;

        public int NonAprsFrameCount => _decoder.NonAprsFrameCount;

        public int FcsFailureCount => _decoder.FcsFailureCount;

        public int UnalignedFrameCount => _decoder.UnalignedFrameCount;

        public int ShortFrameCount => _decoder.ShortFrameCount;

        public int LastFrameLength => _decoder.LastFrameLength;

        public int LastFrameBitCount => _decoder.LastFrameBitCount;

        public int LastFrameCrc => _decoder.LastFrameCrc;

        public bool SignalDetected => _decoder.SignalDetected;

        public int DroppedAudioBlocks => _droppedAudioBlocks;

        public int DroppedPackets => _droppedPackets;

        public bool HasPendingPackets => _resultReadIndex != _resultWriteIndex;

        public void Process(float* buffer, int length)
        {
            var ring = _ring;
            var blockPosition = _blockPosition;
            var blockHasDiscontinuity = _blockHasDiscontinuity;

            fixed (float* block = _inputBlock)
            {
                for (var i = 0; i + 1 < length; i += 2)
                {
                    if (blockPosition == 0 && _discontinuityPending)
                    {
                        _inputBlock[0] = float.NaN;
                        blockPosition = 1;
                        blockHasDiscontinuity = true;
                    }

                    var left = buffer[i];
                    var right = buffer[i + 1];
                    if (float.IsNaN(left) || float.IsInfinity(left))
                    {
                        left = 0;
                    }
                    if (float.IsNaN(right) || float.IsInfinity(right))
                    {
                        right = 0;
                    }
                    _inputBlock[blockPosition] = (left + right) * 0.5f;
                    blockPosition++;

                    if (blockPosition >= BlockLength)
                    {
                        if (ring.Write(block, BlockLength, false))
                        {
                            if (blockHasDiscontinuity)
                            {
                                _discontinuityPending = false;
                            }
                        }
                        else
                        {
                            _discontinuityPending = true;
                            if (_droppedAudioBlocks < int.MaxValue)
                            {
                                _droppedAudioBlocks++;
                            }
                        }
                        blockPosition = 0;
                        blockHasDiscontinuity = false;
                    }
                }
            }

            _blockPosition = blockPosition;
            _blockHasDiscontinuity = blockHasDiscontinuity;
        }

        public bool TryReadPacket(byte[] destination, out int length)
        {
            var readIndex = _resultReadIndex;
            if (readIndex == _resultWriteIndex)
            {
                length = 0;
                return false;
            }

            var result = _packetResults[readIndex];
            length = result.Length;
            Buffer.BlockCopy(result.Bytes, 0, destination, 0, length);

            readIndex++;
            if (readIndex >= PacketSlotCount)
            {
                readIndex = 0;
            }
            _resultReadIndex = readIndex;
            return true;
        }

        public void Dispose()
        {
            Enabled = false;
        }

        private void Start()
        {
            if (_workerThread != null)
            {
                Stop();
            }

            _failure = null;
            _blockPosition = 0;
            _blockHasDiscontinuity = false;
            _discontinuityPending = false;
            _decodedPacketCount = 0;
            _droppedAudioBlocks = 0;
            _droppedPackets = 0;
            _resultReadIndex = 0;
            _resultWriteIndex = 0;
            _ring = new FloatCircularBuffer(BlockLength, SlotCount);
            _workerThread = new Thread(WorkerProc);
            _workerThread.Name = "APRS Decoder Worker";
            _workerThread.Start();
        }

        private void Stop()
        {
            _ring.Close();
            _workerThread.Join();
            _workerThread = null;
            _ring.Dispose();
        }

        private void WorkerProc()
        {
            var ring = _ring;
            var sampleRate = 0.0;

            while (true)
            {
                var block = ring.Acquire();
                if (block == null)
                {
                    return;
                }

                var failed = false;
                try
                {
                    var currentSampleRate = Interlocked.CompareExchange(ref _sampleRate, 0.0, 0.0);
                    if (sampleRate != currentSampleRate)
                    {
                        sampleRate = currentSampleRate;
                        _decoder.Reset(sampleRate);
                    }

                    for (var i = 0; i < BlockLength; i++)
                    {
                        var sample = block[i];
                        if (float.IsNaN(sample) || float.IsInfinity(sample))
                        {
                            _decoder.Reset(sampleRate);
                        }
                        else
                        {
                            _decoder.ProcessSample(sample);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _failure = ex.ToString();
                    _enabled = false;
                    failed = true;
                }

                ring.Release();
                if (failed)
                {
                    return;
                }
            }
        }

        private void OnFrameDecoded(byte[] frame, int length)
        {
            if (_decodedPacketCount < int.MaxValue)
            {
                _decodedPacketCount++;
            }

            var writeIndex = _resultWriteIndex;
            var nextIndex = writeIndex + 1;
            if (nextIndex >= PacketSlotCount)
            {
                nextIndex = 0;
            }
            if (nextIndex == _resultReadIndex)
            {
                if (_droppedPackets < int.MaxValue)
                {
                    _droppedPackets++;
                }
                return;
            }

            var result = _packetResults[writeIndex];
            Buffer.BlockCopy(frame, 0, result.Bytes, 0, length);
            result.Length = length;
            _resultWriteIndex = nextIndex;
        }

        private sealed class PacketResult
        {
            public readonly byte[] Bytes = new byte[MaximumFrameLength];
            public int Length;
        }
    }
}
