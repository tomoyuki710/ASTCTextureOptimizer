using System.Collections.Generic;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;

namespace AstcOptimizerDev.Tests
{
    public class AlphaMetricsTests
    {
        private static readonly MetricsParameters Parameters = MetricsParameters.CreateDefault();

        [Test]
        public void IdenticalImages_ZeroError()
        {
            DecodedMip image = TestImages.Create(64, 64, (x, y) => ((byte)(x * 4), (byte)(y * 4), 100, (byte)((x + y) * 2)));
            MipAlphaMetrics metrics = Evaluate(image, image, new[] { 0.5 });
            Assert.AreEqual(0.0, metrics.AlphaMae);
            Assert.AreEqual(0.0, metrics.AlphaP99);
            Assert.AreEqual(0.0, metrics.Cutoffs[0].MismatchRate);
            Assert.AreEqual(0.0, metrics.Cutoffs[0].AreaDifferencePp);
            Assert.AreEqual(Parameters.CompositeBackgrounds.Length, metrics.Composites.Count);
            foreach (CompositeMetrics composite in metrics.Composites)
            {
                Assert.IsTrue(composite.Color.IsExactMatch, composite.Background);
                Assert.AreEqual(0.0, composite.Color.MeanDeltaE);
            }
        }

        [Test]
        public void UniformAlphaDifference_KnownError()
        {
            DecodedMip reference = TestImages.Solid(32, 32, 50, 100, 150, 200);
            DecodedMip candidate = TestImages.Solid(32, 32, 50, 100, 150, 210);
            MipAlphaMetrics metrics = Evaluate(reference, candidate, new double[0]);
            Assert.AreEqual(10 / 255.0, metrics.AlphaMae, 1e-12);
            Assert.AreEqual(10 / 255.0, metrics.AlphaP99, 1e-12);
            Assert.AreEqual(10 / 255.0, metrics.AlphaMax, 1e-12);
        }

        [Test]
        public void Cutoff_MismatchAndAreaDifference()
        {
            // 参照のアルファは 0..255 のランプ（256 画素）、候補は +1。
            DecodedMip reference = TestImages.Create(256, 1, (x, y) => (0, 0, 0, (byte)x));
            DecodedMip candidate = TestImages.Create(256, 1, (x, y) => (0, 0, 0, (byte)System.Math.Min(255, x + 1)));
            CutoffMetrics cutoff = AlphaMetrics.EvaluateCutoff(reference.Rgba32, candidate.Rgba32, 256, 0.5);

            // alpha/255 >= 0.5 → 参照は 128..255 の 128 画素、候補は 127..255 の 129 画素。
            Assert.AreEqual(128 / 256.0, cutoff.ReferenceOpaqueRate, 1e-12);
            Assert.AreEqual(1 / 256.0, cutoff.MismatchRate, 1e-12);
            Assert.AreEqual(100.0 / 256.0, cutoff.AreaDifferencePp, 1e-12);
        }

        [Test]
        public void Composite_KnownValues()
        {
            // 完全透明の画素は背景色そのもの、完全不透明は元の色そのもの。
            DecodedMip transparent = TestImages.Solid(4, 4, 255, 0, 0, 0);
            PreparedColorImage onWhite = PreparedColorImage.FromComposite(transparent, 255);
            Assert.AreEqual(100.0, onWhite.Lightness[0], 0.01);
            Assert.AreEqual(1.0, onWhite.Red[0], 1e-6);

            DecodedMip opaque = TestImages.Solid(4, 4, 255, 0, 0, 255);
            PreparedColorImage opaqueOnWhite = PreparedColorImage.FromComposite(opaque, 255);
            Assert.AreEqual(53.24, opaqueOnWhite.Lightness[0], 0.01);

            // 半透明（線形空間でブレンド）: 黒背景に白 alpha=128 → 線形 128/255。
            DecodedMip half = TestImages.Solid(4, 4, 255, 255, 255, 128);
            PreparedColorImage halfOnBlack = PreparedColorImage.FromComposite(half, 0);
            double expectedEncoded = ColorSpaceConversion.LinearToSrgb(128 / 255.0);
            Assert.AreEqual(expectedEncoded, halfOnBlack.Red[0], 1e-6);
        }

        [Test]
        public void TransparentRgbDifferencesOnly_DoNotCauseError()
        {
            // 完全透明の画素の RGB だけが異なる場合、合成結果・アルファともに差は 0。
            DecodedMip reference = TestImages.Create(32, 32, (x, y) => x < 16 ? ((byte)255, (byte)0, (byte)0, (byte)0) : ((byte)10, (byte)200, (byte)30, (byte)255));
            DecodedMip candidate = TestImages.Create(32, 32, (x, y) => x < 16 ? ((byte)0, (byte)255, (byte)0, (byte)0) : ((byte)10, (byte)200, (byte)30, (byte)255));
            MipAlphaMetrics metrics = Evaluate(reference, candidate, new[] { 0.5 });
            Assert.AreEqual(0.0, metrics.AlphaMae);
            Assert.AreEqual(0.0, metrics.Cutoffs[0].MismatchRate);
            foreach (CompositeMetrics composite in metrics.Composites)
            {
                Assert.AreEqual(0.0, composite.Color.MaxDeltaE, 1e-9, composite.Background);
            }
        }

        private static MipAlphaMetrics Evaluate(DecodedMip reference, DecodedMip candidate, IReadOnlyList<double> cutoffs)
        {
            PreparedColorImage[] composites = new PreparedColorImage[Parameters.CompositeBackgrounds.Length];
            for (int i = 0; i < composites.Length; i++)
            {
                composites[i] = PreparedColorImage.FromComposite(reference, Parameters.CompositeBackgrounds[i]);
            }

            return AlphaMetrics.Evaluate(reference, candidate, composites, 0, cutoffs, Parameters);
        }
    }
}
