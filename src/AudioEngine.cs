using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace GoldIsComing
{
    internal enum SoundCue { Coin1, Coin2, Coin3, Cascade, Summon, Burst }

    internal sealed class AudioEngine : IDisposable
    {
        private const int Rate = 22050;
        private const int Frames = 384;
        private const int FadeFrames = 110;
        private const uint HeaderDone = 1;
        private const uint CallbackEvent = 0x50000;
        private static readonly int[] Priority = { 1, 1, 1, 2, 3, 3 };
        private static readonly int[] Cooldown = { 180, 180, 180, 500, 600, 800 };
        private static readonly uint HeaderSize = (uint)Marshal.SizeOf(typeof(WaveHeader));
        private static readonly int FlagsOffset = Marshal.OffsetOf(typeof(WaveHeader), "Flags").ToInt32();

        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly object gate = new object();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly short[][] clips;
        private readonly long[] last = { -10000, -10000, -10000, -10000, -10000, -10000 };
        private readonly Thread worker;
        private int queuedCue = -1;
        private bool muted;
        private bool stopping;
        private bool disposed;
        private volatile bool available;
        private int activePriority;
        private long protectedUntil;
        private long lastCoin = -10000;

        internal AudioEngine(byte[][] waves)
        {
            clips = new short[waves.Length][];
            for (int i = 0; i < waves.Length; i++)
                clips[i] = Decode(waves[i]);
            worker = new Thread(OutputLoop);
            worker.Name = "GoldIsComing PCM";
            worker.IsBackground = true;
            worker.Start();
        }

        internal bool Available { get { return available; } }

        internal bool Muted
        {
            get { lock (gate) { return muted; } }
            set
            {
                lock (gate)
                {
                    muted = value;
                    if (muted)
                    {
                        queuedCue = -1;
                        activePriority = 0;
                        protectedUntil = 0;
                    }
                }
                wake.Set();
            }
        }

        internal void Play(SoundCue cue)
        {
            int id = (int)cue;
            lock (gate)
            {
                long now = clock.ElapsedMilliseconds;
                if (stopping || muted || (now < protectedUntil && Priority[id] < activePriority))
                    return;
                if (now - last[id] < Cooldown[id] || (id < 3 && now - lastCoin < 180))
                    return;
                last[id] = now;
                if (id < 3)
                    lastCoin = now;
                queuedCue = id;
                activePriority = Priority[id];
                // Include the small hardware queue so a low-priority cue never cuts a protected cue.
                protectedUntil = now + clips[id].Length * 1000L / Rate + 60L;
            }
            wake.Set();
        }

        private static short[] Decode(byte[] wav)
        {
            using (BinaryReader input = new BinaryReader(new MemoryStream(wav, false)))
            {
                if (Tag(input) != "RIFF")
                    throw new InvalidDataException("Expected RIFF sound.");
                uint envelope = input.ReadUInt32();
                if (envelope + 8L > wav.Length || Tag(input) != "WAVE")
                    throw new InvalidDataException("Invalid WAVE header.");
                bool format = false;
                while (input.BaseStream.Position + 8 <= envelope + 8L)
                {
                    string chunk = Tag(input);
                    uint size = input.ReadUInt32();
                    long start = input.BaseStream.Position;
                    long end = start + size;
                    if (end > envelope + 8L)
                        throw new InvalidDataException("Truncated WAVE chunk.");
                    if (chunk == "fmt " && size >= 16)
                    {
                        format = input.ReadUInt16() == 1 && input.ReadUInt16() == 1 &&
                            input.ReadUInt32() == Rate && input.ReadUInt32() == Rate * 2 &&
                            input.ReadUInt16() == 2 && input.ReadUInt16() == 16;
                        if (!format)
                            throw new InvalidDataException("Expected mono 22050 Hz 16-bit PCM.");
                    }
                    if (chunk == "data" && format && size >= 4 && size % 2 == 0)
                    {
                        short[] samples = new short[size / 2];
                        for (int i = 0; i < samples.Length; i++)
                            samples[i] = input.ReadInt16();
                        return samples;
                    }
                    input.BaseStream.Position = end + (size & 1);
                }
            }
            throw new InvalidDataException("WAVE file has no PCM data.");
        }

        private static string Tag(BinaryReader input)
        {
            return Encoding.ASCII.GetString(input.ReadBytes(4));
        }

        private void OutputLoop()
        {
            IntPtr device = IntPtr.Zero;
            Block[] blocks = new Block[3];
            Voice playing = null;
            Voice fading = null;
            int crossfade = 0;
            long exitAt = -1;
            try
            {
                WaveFormat format = new WaveFormat();
                format.Tag = 1;
                format.Channels = 1;
                format.SampleRate = Rate;
                format.BytesPerSecond = Rate * 2;
                format.BlockAlign = 2;
                format.Bits = 16;
                if (waveOutOpen(out device, uint.MaxValue, ref format,
                    wake.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CallbackEvent) != 0)
                    return;
                for (int i = 0; i < blocks.Length; i++)
                    blocks[i] = new Block(device);
                available = true;

                int nextBlock = 0;
                for (;;)
                {
                    int requested;
                    bool silent;
                    bool ending;
                    lock (gate)
                    {
                        requested = queuedCue;
                        queuedCue = -1;
                        ending = stopping;
                        silent = muted || stopping;
                    }
                    if (ending && exitAt < 0)
                        exitAt = clock.ElapsedMilliseconds + 150;
                    if (silent && playing != null)
                    {
                        fading = playing;
                        playing = null;
                        crossfade = FadeFrames;
                    }
                    if (!silent && requested >= 0)
                    {
                        fading = playing;
                        playing = new Voice(clips[requested]);
                        crossfade = fading == null ? 0 : FadeFrames;
                    }

                    Block block = blocks[nextBlock];
                    while ((playing != null || fading != null) && block.Ready)
                    {
                        for (int i = 0; i < Frames; i++)
                        {
                            float oldGain = (float)crossfade / FadeFrames;
                            float value = (playing == null ? 0 : playing.Next()) * (1f - oldGain);
                            if (fading != null)
                            {
                                value += fading.Next() * oldGain;
                                crossfade--;
                                if (crossfade <= 0)
                                    fading = null;
                            }
                            if (playing != null && playing.Done)
                                playing = null;
                            block.Samples[i] = (short)Math.Max(short.MinValue,
                                Math.Min(short.MaxValue, (int)Math.Round(value)));
                        }
                        if (!block.Submit(device))
                            return;
                        nextBlock = (nextBlock + 1) % blocks.Length;
                        block = blocks[nextBlock];
                    }
                    if (ending)
                    {
                        bool drained = playing == null && fading == null;
                        foreach (Block candidate in blocks)
                            drained &= candidate.Ready;
                        if (drained || clock.ElapsedMilliseconds >= exitAt)
                            break;
                    }
                    wake.WaitOne(playing == null && fading == null && !ending ? 80 : 12);
                }
            }
            catch (InvalidOperationException error)
            {
                Debug.WriteLine(error.Message);
            }
            finally
            {
                available = false;
                if (device != IntPtr.Zero)
                {
                    waveOutReset(device);
                    foreach (Block block in blocks)
                        if (block != null)
                            block.Release(device);
                    waveOutClose(device);
                }
            }
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            lock (gate)
                stopping = true;
            wake.Set();
            worker.Join();
            wake.Dispose();
        }

        private sealed class Voice
        {
            private readonly short[] data;
            private int position;
            internal Voice(short[] samples) { data = samples; }
            internal bool Done { get { return position >= data.Length; } }
            internal short Next() { return Done ? (short)0 : data[position++]; }
        }

        private sealed class Block
        {
            internal readonly short[] Samples = new short[Frames];
            private readonly GCHandle pin;
            private readonly IntPtr header;
            private bool sent;

            internal Block(IntPtr device)
            {
                pin = GCHandle.Alloc(Samples, GCHandleType.Pinned);
                header = Marshal.AllocHGlobal((int)HeaderSize);
                WaveHeader info = new WaveHeader();
                info.Data = pin.AddrOfPinnedObject();
                info.BufferLength = Frames * 2;
                Marshal.StructureToPtr(info, header, false);
                if (waveOutPrepareHeader(device, header, HeaderSize) != 0)
                {
                    Marshal.FreeHGlobal(header);
                    pin.Free();
                    throw new InvalidOperationException("Could not prepare an audio buffer.");
                }
            }

            internal bool Ready
            {
                get { return !sent || (Marshal.ReadInt32(header, FlagsOffset) & HeaderDone) != 0; }
            }

            internal bool Submit(IntPtr device)
            {
                sent = true;
                return waveOutWrite(device, header, HeaderSize) == 0;
            }

            internal void Release(IntPtr device)
            {
                waveOutUnprepareHeader(device, header, HeaderSize);
                Marshal.FreeHGlobal(header);
                pin.Free();
            }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WaveFormat
        {
            internal ushort Tag, Channels;
            internal uint SampleRate, BytesPerSecond;
            internal ushort BlockAlign, Bits, ExtraSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveHeader
        {
            internal IntPtr Data;
            internal uint BufferLength, BytesRecorded;
            internal UIntPtr User;
            internal uint Flags, Loops;
            internal IntPtr Next;
            internal UIntPtr Reserved;
        }

        [DllImport("winmm.dll")] private static extern uint waveOutOpen(out IntPtr h, uint device, ref WaveFormat format,
            IntPtr callback, IntPtr instance, uint flags);
        [DllImport("winmm.dll")] private static extern uint waveOutPrepareHeader(IntPtr h, IntPtr header, uint size);
        [DllImport("winmm.dll")] private static extern uint waveOutWrite(IntPtr h, IntPtr header, uint size);
        [DllImport("winmm.dll")] private static extern uint waveOutUnprepareHeader(IntPtr h, IntPtr header, uint size);
        [DllImport("winmm.dll")] private static extern uint waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] private static extern uint waveOutClose(IntPtr h);
    }
}

