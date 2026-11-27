using System;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// CIEDE2000 色差（Sharma, Wu, Dalal 2005 の式。kL = kC = kH = 1）。
    /// </summary>
    public static class DeltaE2000
    {
        private const double Pow25To7 = 6103515625.0; // 25^7
        private const double DegreesToRadians = Math.PI / 180.0;
        private const double RadiansToDegrees = 180.0 / Math.PI;

        public static double Compute(double l1, double a1, double b1, double l2, double a2, double b2)
        {
            double c1 = Math.Sqrt((a1 * a1) + (b1 * b1));
            double c2 = Math.Sqrt((a2 * a2) + (b2 * b2));
            double cBar = (c1 + c2) / 2.0;
            double cBar7 = Math.Pow(cBar, 7.0);
            double g = 0.5 * (1.0 - Math.Sqrt(cBar7 / (cBar7 + Pow25To7)));

            double a1Prime = (1.0 + g) * a1;
            double a2Prime = (1.0 + g) * a2;
            double c1Prime = Math.Sqrt((a1Prime * a1Prime) + (b1 * b1));
            double c2Prime = Math.Sqrt((a2Prime * a2Prime) + (b2 * b2));
            double h1Prime = HueAngle(b1, a1Prime);
            double h2Prime = HueAngle(b2, a2Prime);

            double deltaLPrime = l2 - l1;
            double deltaCPrime = c2Prime - c1Prime;
            double chromaProduct = c1Prime * c2Prime;

            double deltaHuePrime = 0.0;
            if (chromaProduct != 0.0)
            {
                deltaHuePrime = h2Prime - h1Prime;
                if (deltaHuePrime > 180.0)
                {
                    deltaHuePrime -= 360.0;
                }
                else if (deltaHuePrime < -180.0)
                {
                    deltaHuePrime += 360.0;
                }
            }

            double deltaHPrime = 2.0 * Math.Sqrt(chromaProduct) * Math.Sin(deltaHuePrime * DegreesToRadians / 2.0);

            double lBarPrime = (l1 + l2) / 2.0;
            double cBarPrime = (c1Prime + c2Prime) / 2.0;
            double hBarPrime = MeanHue(h1Prime, h2Prime, chromaProduct);

            double t = 1.0
                - (0.17 * Math.Cos((hBarPrime - 30.0) * DegreesToRadians))
                + (0.24 * Math.Cos(2.0 * hBarPrime * DegreesToRadians))
                + (0.32 * Math.Cos(((3.0 * hBarPrime) + 6.0) * DegreesToRadians))
                - (0.20 * Math.Cos(((4.0 * hBarPrime) - 63.0) * DegreesToRadians));

            double deltaTheta = 30.0 * Math.Exp(-Math.Pow((hBarPrime - 275.0) / 25.0, 2.0));
            double cBarPrime7 = Math.Pow(cBarPrime, 7.0);
            double rC = 2.0 * Math.Sqrt(cBarPrime7 / (cBarPrime7 + Pow25To7));
            double lOffset = (lBarPrime - 50.0) * (lBarPrime - 50.0);
            double sL = 1.0 + ((0.015 * lOffset) / Math.Sqrt(20.0 + lOffset));
            double sC = 1.0 + (0.045 * cBarPrime);
            double sH = 1.0 + (0.015 * cBarPrime * t);
            double rT = -Math.Sin(2.0 * deltaTheta * DegreesToRadians) * rC;

            double lightnessTerm = deltaLPrime / sL;
            double chromaTerm = deltaCPrime / sC;
            double hueTerm = deltaHPrime / sH;
            double sum = (lightnessTerm * lightnessTerm) + (chromaTerm * chromaTerm) + (hueTerm * hueTerm) + (rT * chromaTerm * hueTerm);
            return Math.Sqrt(Math.Max(0.0, sum));
        }

        private static double HueAngle(double b, double aPrime)
        {
            if (b == 0.0 && aPrime == 0.0)
            {
                return 0.0;
            }

            double hue = Math.Atan2(b, aPrime) * RadiansToDegrees;
            return hue < 0.0 ? hue + 360.0 : hue;
        }

        private static double MeanHue(double h1, double h2, double chromaProduct)
        {
            if (chromaProduct == 0.0)
            {
                return h1 + h2;
            }

            double sum = h1 + h2;
            if (Math.Abs(h1 - h2) <= 180.0)
            {
                return sum / 2.0;
            }

            return sum < 360.0 ? (sum + 360.0) / 2.0 : (sum - 360.0) / 2.0;
        }
    }
}
