// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

using AetherAprs.Models.Quantities;

namespace AetherAprs.Tests.Modems;

/// <summary>
/// The impaired channel a receiver is measured on: additive white Gaussian noise in a
/// stated bandwidth, a carrier offset, a sample-rate error and optional two-tap fading.
/// Every draw comes from the seed, so a measurement repeated with the same parameters
/// produces the same signal.
/// </summary>
/// <remarks>
/// The channel is a model, not a radio. It represents exactly the impairments named
/// above and nothing else; a receiver that passes on this channel can still fail on an
/// IF filter shape or a speaker nonlinearity that the model does not express.
/// </remarks>
public sealed class ChannelModel
{
    /// <summary>The signal-to-noise ratio a caller gets when it names none.</summary>
    public const double DefaultSnrDb = 20.0;

    /// <summary>The receiver noise bandwidth a caller gets when it names none.</summary>
    public const double DefaultBandwidthHz = 3000.0;

    /// <summary>The attenuation of the second path in the two-tap model.</summary>
    public const double TwoTapGain = 0.5;

    /// <summary>The delay of the second path in the two-tap model, in milliseconds.</summary>
    public const double TwoTapDelayMilliseconds = 0.2;

    // Odd, so the Hilbert transformer has one centre tap and no half-sample delay.
    private const int HilbertTaps = 63;

    private const double TwoPi = 2.0 * Math.PI;

    private static readonly double[] HilbertKernel = BuildHilbertKernel();

    /// <summary>Initialises the channel.</summary>
    /// <param name="sampleRate">The rate the receiver captures at.</param>
    /// <param name="seed">The seed every draw is derived from.</param>
    /// <param name="snrDb">
    /// The signal-to-noise ratio measured in <paramref name="bandwidth"/>, in decibels.
    /// </param>
    /// <param name="carrierOffset">
    /// The frequency the received signal is shifted by; positive means above the
    /// transmitted frequency.
    /// </param>
    /// <param name="sampleRateError">
    /// The transmitter's clock error as a fraction of the receiver's nominal rate;
    /// 0.005 is half a percent.
    /// </param>
    /// <param name="bandwidth">
    /// The receiver's noise bandwidth; <see cref="DefaultBandwidthHz"/> when omitted.
    /// </param>
    /// <param name="fading">The multipath shape; <see cref="FadingModel.None"/> when omitted.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when a numeric parameter cannot name a channel.
    /// </exception>
    public ChannelModel(
        SampleRate sampleRate,
        int seed,
        double snrDb = DefaultSnrDb,
        FrequencyOffset carrierOffset = default,
        double sampleRateError = 0.0,
        Hertz? bandwidth = null,
        FadingModel fading = FadingModel.None)
    {
        if (!double.IsFinite(snrDb))
        {
            throw new ArgumentOutOfRangeException(
                nameof(snrDb), snrDb, "The signal-to-noise ratio must be finite.");
        }

        if (!double.IsFinite(sampleRateError) || Math.Abs(sampleRateError) >= 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sampleRateError),
                sampleRateError,
                "The sample-rate error is a fraction whose magnitude is below one.");
        }

        Hertz noiseBandwidth = bandwidth ?? Hertz.From(DefaultBandwidthHz);
        if (noiseBandwidth.Value <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(bandwidth), noiseBandwidth.Value, "The noise bandwidth must be positive.");
        }

        SampleRate = sampleRate;
        Seed = seed;
        SnrDb = snrDb;
        CarrierOffset = carrierOffset;
        SampleRateError = sampleRateError;
        Bandwidth = noiseBandwidth;
        Fading = fading;
    }

    /// <summary>Gets the rate the receiver captures at.</summary>
    public SampleRate SampleRate { get; }

    /// <summary>Gets the seed every draw is derived from.</summary>
    public int Seed { get; }

    /// <summary>Gets the signal-to-noise ratio, in decibels, measured in <see cref="Bandwidth"/>.</summary>
    public double SnrDb { get; }

    /// <summary>Gets the frequency the received signal is shifted by.</summary>
    public FrequencyOffset CarrierOffset { get; }

    /// <summary>Gets the transmitter's clock error as a fraction of the nominal rate.</summary>
    public double SampleRateError { get; }

    /// <summary>Gets the receiver's noise bandwidth.</summary>
    public Hertz Bandwidth { get; }

    /// <summary>Gets the multipath shape.</summary>
    public FadingModel Fading { get; }

    /// <summary>
    /// Impairs a clean signal with the impairments this channel describes.
    /// </summary>
    /// <param name="input">The signal the transmitter would have produced.</param>
    /// <returns>The signal the receiver would have heard, the same length or longer.</returns>
    public float[] Apply(ReadOnlySpan<float> input)
    {
        float[] signal = input.ToArray();
        if (signal.Length == 0)
        {
            return signal;
        }

        if (CarrierOffset.Value != 0.0)
        {
            signal = ShiftCarrier(signal);
        }

        if (Fading == FadingModel.TwoTap)
        {
            ApplyTwoTap(signal);
        }

        if (SampleRateError != 0.0)
        {
            signal = Resample(signal);
        }

        AddNoise(signal, SignalPower(signal), new Random(Seed));
        return signal;
    }

    /// <summary>
    /// Produces noise alone, at the density this channel adds to a unit-amplitude
    /// signal. Used where the receiver is asked what it does when nothing was sent.
    /// </summary>
    /// <param name="sampleCount">How many samples of noise to produce.</param>
    /// <returns>The noise, reproducible from the seed.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the count is negative.</exception>
    public float[] Noise(int sampleCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sampleCount);

        float[] noise = new float[sampleCount];
        AddNoise(noise, 1.0, new Random(Seed));
        return noise;
    }

    private static double[] BuildHilbertKernel()
    {
        // The ideal Hilbert transformer's impulse response, truncated and windowed so
        // the shift rejects the mirror image instead of producing one at the wrong side
        // of the carrier.
        int centre = HilbertTaps / 2;
        double[] kernel = new double[HilbertTaps];
        for (int index = 0; index < HilbertTaps; index++)
        {
            int offset = index - centre;
            double ideal = (offset != 0) && ((offset & 1) != 0) ? 2.0 / (Math.PI * offset) : 0.0;
            double window = 0.54 - (0.46 * Math.Cos(TwoPi * index / (HilbertTaps - 1)));
            kernel[index] = ideal * window;
        }

        return kernel;
    }

    private static double SignalPower(ReadOnlySpan<float> signal)
    {
        double sum = 0.0;
        for (int index = 0; index < signal.Length; index++)
        {
            sum += signal[index] * (double)signal[index];
        }

        return sum / signal.Length;
    }

    private static double Gaussian(Random random)
    {
        double uniform1 = 1.0 - random.NextDouble();
        double uniform2 = random.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(uniform1)) * Math.Cos(TwoPi * uniform2);
    }

    private float[] ShiftCarrier(float[] signal)
    {
        // A real signal cannot be shifted by multiplying it with a cosine: that produces
        // both the shifted tone and its mirror image. The shift is applied to the analytic
        // signal instead, built from the signal and its Hilbert transform.
        int centre = HilbertTaps / 2;
        double increment = TwoPi * CarrierOffset.Value / SampleRate.Value;
        float[] output = new float[signal.Length];
        for (int index = 0; index < signal.Length; index++)
        {
            // The kernel is symmetric about its centre tap, so the transform of the
            // sample at this index is the convolution anchored at index + centre. The
            // signal is read as silence outside its bounds rather than truncated, so the
            // last bits of a frame are not lost with the tail.
            int newest = index + centre;
            double quadrature = 0.0;
            for (int tap = 0; tap < HilbertTaps; tap++)
            {
                int source = newest - tap;
                if (source < 0 || source >= signal.Length)
                {
                    continue;
                }

                quadrature += HilbertKernel[tap] * signal[source];
            }

            double phase = increment * index;
            output[index] = (float)((signal[index] * Math.Cos(phase)) - (quadrature * Math.Sin(phase)));
        }

        return output;
    }

    private void ApplyTwoTap(float[] signal)
    {
        int delay = Math.Max(1, (int)Math.Round(TwoTapDelayMilliseconds / 1000.0 * SampleRate.Value));
        for (int index = signal.Length - 1; index >= delay; index--)
        {
            signal[index] += (float)(TwoTapGain * signal[index - delay]);
        }
    }

    private float[] Resample(float[] signal)
    {
        // The transmitter's bit clock runs at (1 + error) times the receiver's nominal
        // rate, so a symbol occupies (1 + error) times as many received samples.
        double ratio = 1.0 + SampleRateError;
        int length = (int)Math.Round(signal.Length * ratio, MidpointRounding.AwayFromZero);
        float[] output = new float[length];
        for (int index = 0; index < length; index++)
        {
            double source = index / ratio;
            int lower = (int)Math.Floor(source);
            double fraction = source - lower;
            int upper = Math.Min(lower + 1, signal.Length - 1);
            lower = Math.Min(lower, signal.Length - 1);
            output[index] = (float)((signal[lower] * (1.0 - fraction)) + (signal[upper] * fraction));
        }

        return output;
    }

    private void AddNoise(float[] signal, double signalPower, Random random)
    {
        // The noise is white across the whole captured band; its density is set so that
        // the power falling inside the receiver's bandwidth equals the stated ratio.
        double signalToNoise = Math.Pow(10.0, SnrDb / 10.0);
        double nyquist = SampleRate.Value / 2.0;
        double variance = signalPower / signalToNoise * (nyquist / Bandwidth.Value);
        double deviation = Math.Sqrt(variance);
        for (int index = 0; index < signal.Length; index++)
        {
            signal[index] += (float)(deviation * Gaussian(random));
        }
    }
}
