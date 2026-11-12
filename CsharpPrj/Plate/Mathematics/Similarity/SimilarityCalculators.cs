using System;
using System.Linq;

namespace MathematicalAlgorithms
{
    public static class SimilarityCalculators
    {
        public static double PearsonCorrelation(double[] x, double[] y)
        {
            if (x == null || y == null || x.Length != y.Length || x.Length < 2)
                return 0;

            int n = x.Length;
            double sumX = x.Sum(), sumY = y.Sum();
            double sumXY = 0, sumX2 = 0, sumY2 = 0;

            for (int i = 0; i < n; i++)
            {
                sumXY += x[i] * y[i];
                sumX2 += x[i] * x[i];
                sumY2 += y[i] * y[i];
            }

            double numerator = n * sumXY - sumX * sumY;
            double denominator = Math.Sqrt((n * sumX2 - sumX * sumX) * (n * sumY2 - sumY * sumY));

            return Math.Abs(denominator) < MathConstants.EPSILON ? 0 : numerator / denominator;
        }
    }
}
