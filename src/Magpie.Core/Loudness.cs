namespace Magpie.Core;

/// <summary>Measures how loud a sound is heard by ITU-R BS.1770-4 integrated loudness, in LUFS, and turns a sound up or down to a chosen loudness with one gain. Every channel counts equally.</summary>
public static class Loudness
{
    // ====================
    // Constants
    // ====================
    /// <summary>The loudest a leveled sample may be, in dBFS.</summary>
    public const double PeakCeiling = -1;

    // Blocks are 400 ms long and start every 100 ms
    const double StepSeconds = 0.1;
    const int StepsPerBlock = 4;
    const double AbsoluteGate = -70;
    const double RelativeGate = -10;

    // ====================
    // Public Methods
    // ====================
    /// <summary>The sound's integrated loudness in LUFS; negative infinity when no block is louder than -70 LUFS. A sound shorter than one 400 ms block is measured whole.</summary>
    public static double Measure(Samples samples)
    {
        var blocks = BlockPowers(samples);
        var audible = blocks.Where(power => Lufs(power) > AbsoluteGate).ToList();
        if (audible.Count == 0)
            return double.NegativeInfinity;
        double threshold = Lufs(audible.Average()) + RelativeGate;
        return Lufs(audible.Where(power => Lufs(power) > threshold).Average());
    }

    /// <summary>The sound scaled by one gain to the target loudness, or below it when that gain would put its loudest sample over the peak ceiling (Capped). Reached is the loudness the scaled sound has; a sound too quiet to measure comes back as it is, with Reached at negative infinity.</summary>
    public static (Samples Samples, double Reached, bool Capped) Level(Samples samples, double targetLufs)
    {
        double measured = Measure(samples);
        if (double.IsNegativeInfinity(measured))
            return (samples, measured, false);
        double wanted = targetLufs - measured;
        double allowed = PeakCeiling - 20 * Math.Log10(samples.Data.Max(Math.Abs));
        double gainDb = Math.Min(wanted, allowed);
        float gain = (float)Math.Pow(10, gainDb / 20);
        return (samples with { Data = samples.Data.Select(s => s * gain).ToArray() }, measured + gainDb, allowed < wanted);
    }

    // ====================
    // Internal Helpers
    // ====================
    static double Lufs(double meanPower) => -0.691 + 10 * Math.Log10(meanPower);

    // The mean K-weighted power of each 400 ms block, summed over channels; a sound shorter than one block is one block of its own length
    static List<double> BlockPowers(Samples samples)
    {
        int channels = samples.Channels, frames = samples.Frames;
        int step = (int)Math.Round(samples.SampleRate * StepSeconds);
        var filters = Enumerable.Range(0, channels).Select(_ => new KWeighting(samples.SampleRate)).ToArray();
        // Power summed over each 100 ms step, then four steps make a block
        var stepSums = new List<double>();
        double sum = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            for (int c = 0; c < channels; c++)
            {
                double weighted = filters[c].Next(samples.Data[frame * channels + c]);
                sum += weighted * weighted;
            }
            if ((frame + 1) % step == 0)
            {
                stepSums.Add(sum);
                sum = 0;
            }
        }
        if (stepSums.Count < StepsPerBlock)
            return frames == 0 ? [] : [(stepSums.Sum() + sum) / frames];
        int blockFrames = step * StepsPerBlock;
        return Enumerable.Range(0, stepSums.Count - StepsPerBlock + 1)
            .Select(first => stepSums.GetRange(first, StepsPerBlock).Sum() / blockFrames)
            .ToList();
    }

    /// <summary>The BS.1770 K-weighting for one channel: a high shelf for the head's effect, then a high-pass, both worked out for the sample rate.</summary>
    sealed class KWeighting
    {
        readonly Biquad shelf;
        readonly Biquad highPass;

        public KWeighting(int sampleRate)
        {
            // Pole and gain values from the BS.1770 filter, which the standard lists only at 48 kHz
            double k = Math.Tan(Math.PI * 1681.974450955533 / sampleRate);
            double q = 0.7071752369554196;
            double vh = Math.Pow(10, 3.999843853973347 / 20);
            double vb = Math.Pow(vh, 0.4996667741545416);
            double a0 = 1 + k / q + k * k;
            shelf = new Biquad((vh + vb * k / q + k * k) / a0, 2 * (k * k - vh) / a0, (vh - vb * k / q + k * k) / a0, 2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0);

            k = Math.Tan(Math.PI * 38.13547087602444 / sampleRate);
            q = 0.5003270373238773;
            a0 = 1 + k / q + k * k;
            highPass = new Biquad(1, -2, 1, 2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0);
        }

        public double Next(double input) => highPass.Next(shelf.Next(input));
    }

    /// <summary>A second-order filter with a normalized first feedback term.</summary>
    sealed class Biquad(double b0, double b1, double b2, double a1, double a2)
    {
        double z1, z2;

        public double Next(double input)
        {
            double output = b0 * input + z1;
            z1 = b1 * input - a1 * output + z2;
            z2 = b2 * input - a2 * output;
            return output;
        }
    }
}
