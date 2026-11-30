#region USINGS
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
#endregion

namespace MathematicalAlgorithms
{
    public static class Maths
    {
        #region 激活函数

        public static class Activation
        {
            public static double ReLU(double x) => ActivationFunctions.ReLU(x);

            public static double GELU(double x) => ActivationFunctions.GELU(x);

            public static double Swish(double x) => ActivationFunctions.Swish(x);

            public static double Sigmoid(double x) => ActivationFunctions.Sigmoid(x);

            public static double Tanh(double x) => ActivationFunctions.Tanh(x);

            public static double Softplus(double x) => ActivationFunctions.Softplus(x);

            public static double PReLU(double x, double alpha) => ActivationFunctions.PReLU(x, alpha);

            public static double ELU(double x, double alpha) => ActivationFunctions.ELU(x, alpha);

            public static double LeakyReLU(double x, double alpha) => ActivationFunctions.LeakyReLU(x, alpha);

            public static double Apply(double x, ActivationType type) => ActivationFunctions.Apply(x, type);

            public static string GetName(ActivationType type) => ActivationFunctions.GetName(type);

            public static bool IsValid(double value, ActivationType type) => ActivationFunctions.IsValidActivation(value, type);
        }

        #endregion

        #region 广播操作

        public static class Broadcast
        {
            public static int[] GetShape(int[] shapeA, int[] shapeB) => BroadcastHelper.GetBroadcastShape(shapeA, shapeB);

            public static bool CanBroadcast(int[] shapeA, int[] shapeB) => BroadcastHelper.CanBroadcast(shapeA, shapeB);

            public static int[] GetSourceIndex(int[] targetIndices, int[] sourceShape) => BroadcastHelper.GetSourceIndex(targetIndices, sourceShape);

            public static (int srcI, int srcJ) GetSourceIndex2D(int i, int j, int sourceRows, int sourceCols)
                => BroadcastHelper.GetSourceIndex2D(i, j, sourceRows, sourceCols);

            public static bool HasBroadcastDim(int[] shape) => BroadcastHelper.HasBroadcastDim(shape);

            public static double[,] Add(double[,] a, double[,] b) => BroadcastOperations.Add(a, b);

            public static double[,] Subtract(double[,] a, double[,] b) => BroadcastOperations.Subtract(a, b);

            public static double[,] Multiply(double[,] a, double[,] b) => BroadcastOperations.Multiply(a, b);

            public static double[,] Divide(double[,] a, double[,] b) => BroadcastOperations.Divide(a, b);

            public static double[,] BinaryOp(double[,] a, double[,] b, Func<double, double, double> op)
                => BroadcastOperations.BroadcastBinaryOp(a, b, op);

            public static Task<double[,]> AddAsync(double[,] a, double[,] b, CancellationToken ct = default)
                => BroadcastOperations.AddAsync(a, b, ct);

            public static Task<double[,]> SubtractAsync(double[,] a, double[,] b, CancellationToken ct = default)
                => BroadcastOperations.SubtractAsync(a, b, ct);

            public static Task<double[,]> MultiplyAsync(double[,] a, double[,] b, CancellationToken ct = default)
                => BroadcastOperations.MultiplyAsync(a, b, ct);

            public static Task<double[,]> DivideAsync(double[,] a, double[,] b, CancellationToken ct = default)
                => BroadcastOperations.DivideAsync(a, b, ct);
        }

        #endregion

        #region 归一化

        public static class Normalization
        {
            public static double[,] LayerNorm(double[,] input, double[] gamma, double[] beta, double eps = 1e-5)
                => NormalizationOperations.LayerNorm(input, gamma, beta, eps);

            public static Task<double[,]> LayerNormAsync(double[,] input, double[] gamma, double[] beta, double eps = 1e-5, CancellationToken ct = default)
                => NormalizationOperations.LayerNormAsync(input, gamma, beta, eps, ct);

            public static double[,] RMSNorm(double[,] input, double[] gamma, double eps = 1e-5)
                => NormalizationOperations.RMSNorm(input, gamma, eps);

            public static Task<double[,]> RMSNormAsync(double[,] input, double[] gamma, double eps = 1e-5, CancellationToken ct = default)
                => NormalizationOperations.RMSNormAsync(input, gamma, eps, ct);
        }

        #endregion

        #region 归约操作

        public static class Reduce
        {
            public static double Mean(double[] input) => ReduceOperations.Mean(input);

            public static double[,] Mean(double[,] input, int dim) => ReduceOperations.Mean(input, dim);

            public static double Var(double[] input) => ReduceOperations.Var(input);

            public static double[,] Var(double[,] input, int dim) => ReduceOperations.Var(input, dim);

            public static double Sum(double[] input) => ReduceOperations.Sum(input);

            public static double[,] Sum(double[,] input, int dim) => ReduceOperations.Sum(input, dim);

            public static double Max(double[] input) => ReduceOperations.Max(input);

            public static double[,] Max(double[,] input, int dim) => ReduceOperations.Max(input, dim);

            public static int ArgMax(double[] input) => ReduceOperations.ArgMax(input);

            public static double[,] ArgMax(double[,] input, int dim) => ReduceOperations.ArgMax(input, dim);

            public static double Reduce1D(double[] input, Func<ReadOnlySpan<double>, double> reducer)
                => ReduceOperations.Reduce(input, reducer);

            public static double[,] Reduce2D(double[,] input, int dim, Func<ReadOnlySpan<double>, double> reducer)
                => ReduceOperations.Reduce(input, dim, reducer);
        }

        #endregion

        #region 采样操作

        public static class Sampling
        {
            public static double[] Softmax(double[] logits, double temperature = 1.0)
                => SamplingOperations.Softmax(logits, temperature);

            public static (int index, double prob)[] GetTopK(double[] probs, int k)
                => SamplingOperations.GetTopK(probs, k);

            public static int SampleToken(double[] logits, double temperature, int topK, double topP, double minP, Random rng)
                => SamplingOperations.SampleToken(logits, temperature, topK, topP, minP, rng);

            public static int SampleFromDistribution(double[] probs, Random rng)
                => SamplingOperations.SampleFromDistribution(probs, rng);

            public static double[] CorrectDistribution(double[] probs, int rejectedToken)
                => SamplingOperations.CorrectDistribution(probs, rejectedToken);
        }

        #endregion

        #region Softmax

        public static class Softmax
        {
            public static double[] Compute(double[] input) => SoftmaxCalculator.Compute(input);

            public static double[,] Compute(double[,] input, int dim = 1) => SoftmaxCalculator.Compute(input, dim);

            public static double[,,] Compute(double[,,] input) => SoftmaxCalculator.Compute(input);

            public static double[,] Compute2D(double[,] input) => SoftmaxCalculator.ComputeSoftmax2D(input);

            public static double[] LogSoftmax(double[] input) => SoftmaxCalculator.LogSoftmax(input);
        }

        #endregion

        #region 张量工厂

        public static class Tensor
        {
            public static double[,] Zeros(int rows, int cols) => TensorFactory.Zeros(rows, cols);

            public static double[,] Ones(int rows, int cols) => TensorFactory.Ones(rows, cols);

            public static double[,] Fill(int rows, int cols, double value) => TensorFactory.Fill(rows, cols, value);

            public static double[,] Random(int rows, int cols, Random? rng = null) => TensorFactory.Random(rows, cols, rng);

            public static double[,] Identity(int size) => TensorFactory.Identity(size);

            public static double[,] Diagonal(double[] diagonal) => TensorFactory.Diagonal(diagonal);

            public static double[,] Create<TState>(int rows, int cols, TState state, Func<TState, int, int, double> valueProvider)
                => TensorFactory.Create(rows, cols, state, valueProvider);

            public static double[,] FromArray(double[] data, int rows, int cols) => TensorFactory.FromArray(data, rows, cols);

            public static double[,] FromJaggedArray(double[][] jaggedArray) => TensorFactory.FromJaggedArray(jaggedArray);
        }

        #endregion

        #region 一元运算

        public static class Unary
        {
            public static double[] Apply(double[] input, Func<double, double> func) => UnaryOperations.Apply(input, func);

            public static double[,] Apply(double[,] input, Func<double, double> func) => UnaryOperations.Apply(input, func);

            public static double[] AddScalar(double[] input, double scalar) => UnaryOperations.AddScalar(input, scalar);

            public static double[,] AddScalar(double[,] input, double scalar) => UnaryOperations.AddScalar(input, scalar);

            public static double[] MultiplyScalar(double[] input, double scalar) => UnaryOperations.MultiplyScalar(input, scalar);

            public static double[,] MultiplyScalar(double[,] input, double scalar) => UnaryOperations.MultiplyScalar(input, scalar);

            public static double[] DivideScalar(double[] input, double scalar) => UnaryOperations.DivideScalar(input, scalar);

            public static double[,] DivideScalar(double[,] input, double scalar) => UnaryOperations.DivideScalar(input, scalar);

            public static double[] SubtractScalar(double[] input, double scalar) => UnaryOperations.SubtractScalar(input, scalar);

            public static double[,] SubtractScalar(double[,] input, double scalar) => UnaryOperations.SubtractScalar(input, scalar);

            public static double[] Abs(double[] input) => UnaryOperations.Abs(input);

            public static double[,] Abs(double[,] input) => UnaryOperations.Abs(input);

            public static double[] Square(double[] input) => UnaryOperations.Square(input);

            public static double[,] Square(double[,] input) => UnaryOperations.Square(input);

            public static double[] Sqrt(double[] input) => UnaryOperations.Sqrt(input);

            public static double[,] Sqrt(double[,] input) => UnaryOperations.Sqrt(input);

            public static double[] Exp(double[] input) => UnaryOperations.Exp(input);

            public static double[,] Exp(double[,] input) => UnaryOperations.Exp(input);

            public static double[] Log(double[] input) => UnaryOperations.Log(input);

            public static double[,] Log(double[,] input) => UnaryOperations.Log(input);
        }

        #endregion

        #region 距离计算

        public static class Distance
        {
            public static double Euclidean(double[] a, double[] b) => DistanceCalculator.EuclideanDistance(a, b);

            public static double Manhattan(double[] a, double[] b) => DistanceCalculator.ManhattanDistance(a, b);

            public static double CosineSimilarity(double[] a, double[] b) => DistanceCalculator.CosineSimilarity(a, b);

            public static double CosineDistance(double[] a, double[] b) => DistanceCalculator.CosineDistance(a, b);

            public static double JaccardSimilarity<T>(HashSet<T> set1, HashSet<T> set2) => DistanceCalculator.JaccardSimilarity(set1, set2);

            public static double JaccardDistance<T>(HashSet<T> set1, HashSet<T> set2) => DistanceCalculator.JaccardDistance(set1, set2);

            public static int HammingDistance(string str1, string str2) => DistanceCalculator.HammingDistance(str1, str2);

            public static double Chebyshev(double[] a, double[] b) => DistanceCalculator.ChebyshevDistance(a, b);

            public static double Minkowski(double[] a, double[] b, double p) => DistanceCalculator.MinkowskiDistance(a, b, p);

            public static IDistanceCalculator CreateCalculator(DistanceMetricType metric)
                => DistanceCalculatorFactory.Create(metric);
        }

        #endregion

        #region 相似度

        public static class Similarity
        {
            /// <summary>Jaccard 相似度契约：双空集 = 1.0；null → ArgumentNullException。</summary>
            public static double Jaccard(HashSet<string> setA, HashSet<string> setB)
                => DistanceCalculator.JaccardSimilarity(setA, setB);

            /// <summary>余弦相似度契约：任一范数 &lt; 1e-10 → 0；null/长度不等 → ArgumentException。</summary>
            public static double Cosine(double[] vectorA, double[] vectorB)
                => DistanceCalculator.CosineSimilarity(vectorA, vectorB);

            public static double PearsonCorrelation(double[] x, double[] y)
                => SimilarityCalculators.PearsonCorrelation(x, y);
        }

        #endregion

        #region 向量运算

        public static class Vector
        {
            public static double EuclideanDistance(double[] a, double[] b) => VectorMath.EuclideanDistance(a, b);

            public static double ManhattanDistance(double[] a, double[] b) => VectorMath.ManhattanDistance(a, b);

            public static double CosineDistance(double[] a, double[] b) => VectorMath.CosineDistance(a, b);

            public static double[] Normalize(double[] vector) => VectorMath.Normalize(vector);

            public static double DotProduct(double[] a, double[] b) => VectorMath.DotProduct(a, b);

            public static double[] Centroid(IEnumerable<double[]> vectors) => VectorOperations.CalculateCentroid(vectors);

            public static List<double[]> Standardize(List<double[]> features) => VectorOperations.StandardizeFeatures(features);

            public static double Norm(double[] vector) => VectorOperations.Norm(vector);
        }

        #endregion

        #region 矩阵运算

        public static class Matrix
        {
            public static MathNet.Numerics.LinearAlgebra.Matrix<double> ToMatrix(List<double[]> vectors)
                => MatrixOperations.ConvertToMatrix(vectors);

            public static List<double[]> FromMatrix(MathNet.Numerics.LinearAlgebra.Matrix<double> matrix)
                => MatrixOperations.ConvertFromMatrix(matrix);
        }

        #endregion

        #region 聚类算法

        public static class Clustering
        {
            public static List<Cluster<double[]>> KMeans(double[][] data, int k)
                => ClusteringAlgorithms.KMeans(data, k);

            public static List<Cluster<double[]>> Hierarchical(double[][] data)
                => ClusteringAlgorithms.HierarchicalClustering(data);

            public static List<Cluster<double[]>> DBSCAN(double[][] data, double epsilon, int minPoints)
                => ClusteringAlgorithms.DBSCAN(data, epsilon, minPoints);

            public static List<Cluster<double[]>> KMeansAlias(double[][] data, int nClusters)
                => ClusteringAlgorithms.KMeansAliasClustering(data, nClusters);

            public static List<Cluster<double[]>> AffinityPropagation(double[][] data)
                => ClusteringAlgorithms.AffinityPropagation(data);

            public static List<Cluster<double[]>> MeanShift(double[][] data)
                => ClusteringAlgorithms.MeanShift(data);

            public static List<Cluster<double[]>> GaussianMixture(double[][] data, int nComponents)
                => ClusteringAlgorithms.GaussianMixture(data, nComponents);

            public static List<Cluster<double[]>> FuzzyCMeans(double[][] data, int nClusters, double m = 2.0)
                => ClusteringAlgorithms.FuzzyCMeans(data, nClusters, m);

            public static List<Cluster<double[]>> BIRCH(double[][] data, int nClusters, double threshold = 0.5)
                => ClusteringAlgorithms.BIRCH(data, nClusters, threshold);

            public static List<Cluster<double[]>> Optics(double[][] data, double epsilon, int minPoints)
                => ClusteringAlgorithms.Optics(data, epsilon, minPoints);

            public static KMeansClusterer CreateKMeansClusterer(int numClusters, int maxIterations = 100,
                DistanceMetricType metric = DistanceMetricType.Euclidean, int numAttempts = 10)
                => new(numClusters, maxIterations, metric, numAttempts);

            public static KMeansClustering<T> CreateKMeansAnalyzer<T>(ClusteringConfig? config = null,
                DistanceMetricType metricType = DistanceMetricType.Euclidean)
                => new(config, metricType);

            public static HierarchicalClustering<T> CreateHierarchicalAnalyzer<T>(ClusteringConfig? config = null,
                LinkageMethod linkageMethod = LinkageMethod.Average,
                DistanceMetricType metricType = DistanceMetricType.Euclidean)
                => new(config, linkageMethod, metricType);
        }

        #endregion

        #region 统计分析

        public static class Statistics
        {
            public static double Entropy(IEnumerable<double> probabilities)
                => StatisticalAnalysis.CalculateEntropy(probabilities);

            public static double Entropy(IEnumerable<int> counts)
                => StatisticalAnalysis.CalculateEntropy(counts);

            public static double Gini(IEnumerable<double> probabilities)
                => StatisticalAnalysis.CalculateGini(probabilities);

            public static double Gini(IEnumerable<int> counts)
                => StatisticalAnalysis.CalculateGini(counts);

            public static double Variance(IEnumerable<double> values)
                => StatisticalAnalysis.CalculateVariance(values);

            public static double Skewness(IEnumerable<double> values)
                => StatisticalAnalysis.CalculateSkewness(values);

            public static double Kurtosis(IEnumerable<double> values)
                => StatisticalAnalysis.CalculateKurtosis(values);

            public static double SilhouetteScore(List<double[]> data, int[] labels, DistanceMetricType metric = DistanceMetricType.Euclidean)
                => StatisticalAnalysis.CalculateSilhouetteScore(data, labels, metric);

            public static double Mean(double[] values)
                => ReduceOperations.Mean(values);

            public static double Median(IEnumerable<double> values)
                => StatisticalAnalysis.Median(values);

            public static double StandardDeviation(IEnumerable<double> values, bool isSample = true)
                => Maths.Utility.StandardDeviation(values, isSample);
        }

        #endregion

        #region 旋转位置编码 (RoPE)

        public static class RotaryPositionEncoding
        {
            public static (double[,] cos, double[,] sin) PrecomputeFrequencies(int seqLen, int dim, double theta = 10000.0)
                => global::MathematicalAlgorithms.RotaryPositionEncoding.PrecomputeFrequencies(seqLen, dim, theta);

            public static double[] ApplyRotation(double[] x, double[] cos, double[] sin, int halfDim)
                => global::MathematicalAlgorithms.RotaryPositionEncoding.ApplyRotation(x, cos, sin, halfDim);
        }

        #endregion

        #region 维度辅助

        public static class Dimension
        {
            public static void Validate(int dim, int maxDim) => DimensionHelper.ValidateDim(dim, maxDim);

            public static int Normalize(int dim, int totalDims) => DimensionHelper.NormalizeDim(dim, totalDims);

            public static string GetName(int dim) => DimensionHelper.GetDimName(dim);

            public static int[] GetReducedShape(int[] shape, int dim, bool keepDim)
                => DimensionHelper.GetReducedShape(shape, dim, keepDim);

            public static int[] GetTransposedShape(int[] shape, int dim1, int dim2)
                => DimensionHelper.GetTransposedShape(shape, dim1, dim2);

            public static int[] BroadcastShapes(int[] shapeA, int[] shapeB)
                => DimensionHelper.BroadcastShapes(shapeA, shapeB);

            public static bool CanBroadcast(int[] shapeA, int[] shapeB)
                => DimensionHelper.CanBroadcast(shapeA, shapeB);

            public static int[] GetBroadcastSourceIndex(int[] targetIndices, int[] sourceShape)
                => DimensionHelper.GetBroadcastSourceIndex(targetIndices, sourceShape);
        }

        #endregion

        #region 数学工具

        public static class Utility
        {
            private static readonly MathUtility _instance = new();

            public static double SafeLog(double value, double baseValue = Math.E)
                => _instance.SafeLog(value, baseValue);

            public static double WeightedAverage(IEnumerable<double> values, IEnumerable<double> weights)
                => _instance.WeightedAverage(values, weights);

            public static double StandardDeviation(IEnumerable<double> values, bool isSample = true)
                => _instance.StandardDeviation(values, isSample);

            public static double Percentile(IEnumerable<double> values, double percentile)
                => _instance.Percentile(values, percentile);

            public static double LinearInterpolation(double x, double x0, double x1, double y0, double y1)
                => _instance.LinearInterpolation(x, x0, x1, y0, y1);
        }

        #endregion

        #region 数学常量

        public static class Constants
        {
            public const double Epsilon = MathConstants.EPSILON;

            public const int ParallelThreshold = MathConstants.PARALLEL_THRESHOLD;

            public const int DefaultKMeansIterations = MathConstants.DEFAULT_KMEANS_ITERATIONS;

            public const int MinimumSampleSize = MathConstants.MINIMUM_SAMPLE_SIZE;

            public const double DefaultMergeThreshold = MathConstants.DEFAULT_MERGE_THRESHOLD;
        }

        #endregion

        #region 内存管理

        public static class Memory
        {
            public static bool HasSufficient(long requiredBytes, object? config = null)
                => MemoryManager.HasSufficientMemory(requiredBytes, config);

            public static long GetCurrentUsage() => MemoryManager.GetCurrentMemoryUsage();

            public static string FormatBytes(long bytes) => MemoryManager.FormatBytes(bytes);
        }

        #endregion

        #region 变换框架 (Transform)

        public static class Transform
        {
            private static readonly TransformRegistry _registry = new();

            public static TransformRegistry Registry => _registry;

            public static Task<TransformResult<TOutput>> RunAsync<TInput, TOutput>(
                string transformName,
                TInput input,
                TransformConfig? config = null,
                IProgress<ComputationProgress>? progress = null,
                CancellationToken cancellationToken = default)
                => _registry.TransformAsync<TInput, TOutput>(transformName, input, config, progress, cancellationToken);

            public static void Register<TInput, TOutput>(string name, ITransform<TInput, TOutput> transform)
                => _registry.Register(name, transform);

            public static bool HasTransform(string name) => _registry.HasTransform(name);

            public static IReadOnlyCollection<string> GetTransformNames() => _registry.GetTransformNames();
        }

        #endregion

        #region 场与采样（Fields）

        /// <summary>场与网格门面：格心口径、三线性采样、梯度。</summary>
        public static class Fields
        {
            public static double Trilinear(
                System.ReadOnlySpan<double> values,
                in global::MathematicalAlgorithms.Fields.Grid3 grid,
                double x, double y, double z,
                global::MathematicalAlgorithms.Fields.BoundaryPolicy policy =
                    global::MathematicalAlgorithms.Fields.BoundaryPolicy.Outside,
                double outside = double.PositiveInfinity) =>
                global::MathematicalAlgorithms.Fields.FieldSampling.Trilinear(
                    values, in grid, x, y, z, policy, outside);

            public static double TrilinearSkipNonFinite(
                System.ReadOnlySpan<double> values,
                in global::MathematicalAlgorithms.Fields.Grid3 grid,
                double x, double y, double z,
                double fill = double.PositiveInfinity) =>
                global::MathematicalAlgorithms.Fields.FieldSampling.TrilinearSkipNonFinite(
                    values, in grid, x, y, z, fill);

            public static void Gradient(
                System.ReadOnlySpan<double> values,
                in global::MathematicalAlgorithms.Fields.Grid3 grid,
                double x, double y, double z,
                out double gx, out double gy, out double gz) =>
                global::MathematicalAlgorithms.Fields.FieldSampling.Gradient(
                    values, in grid, x, y, z, out gx, out gy, out gz);

            public static void Velocity(
                System.ReadOnlySpan<double> wx,
                System.ReadOnlySpan<double> wy,
                System.ReadOnlySpan<double> wz,
                in global::MathematicalAlgorithms.Fields.Grid3 grid,
                double x, double y, double z,
                out double vx, out double vy, out double vz) =>
                global::MathematicalAlgorithms.Fields.VectorField3.Trilinear(
                    wx, wy, wz, in grid, x, y, z, out vx, out vy, out vz);

            /// <summary>构造格心标量场视图（非热路径；每帧热路径直接对 Span 采样）。</summary>
            public static global::MathematicalAlgorithms.Fields.ScalarField3 Scalar(
                in global::MathematicalAlgorithms.Fields.Grid3 grid, double[] values) =>
                new global::MathematicalAlgorithms.Fields.ScalarField3(in grid, values);

            /// <summary>构造格心三分量矢量场视图（非热路径）。</summary>
            public static global::MathematicalAlgorithms.Fields.VectorField3 Vector(
                in global::MathematicalAlgorithms.Fields.Grid3 grid,
                double[] x, double[] y, double[] z) =>
                new global::MathematicalAlgorithms.Fields.VectorField3(in grid, x, y, z);

            /// <summary>按 <see cref="global::MathematicalAlgorithms.Fields.IScalarField3"/> 端口采样（越界语义由实现定义）。</summary>
            public static double Sample(
                global::MathematicalAlgorithms.Fields.IScalarField3 field,
                double x, double y, double z) =>
                (field ?? throw new System.ArgumentNullException(nameof(field))).Sample(x, y, z);

            /// <summary>构造规则三维格（格心口径与索引口径由 <see cref="global::MathematicalAlgorithms.Fields.Grid3"/> 定义）。</summary>
            public static global::MathematicalAlgorithms.Fields.Grid3 Grid(
                double originX, double originY, double originZ,
                double stepCm, int nx, int ny, int nz) =>
                new(originX, originY, originZ, stepCm, nx, ny, nz);
        }

        #endregion

        #region 守恒输运（Transport）

        /// <summary>守恒输运门面：迎风通量 + 质量守恒的 rho/phi 平流。</summary>
        public static class Transport
        {
            public static void Advect(
                System.Span<double> rho,
                System.Span<double> phi,
                System.ReadOnlySpan<double> wx,
                System.ReadOnlySpan<double> wy,
                System.ReadOnlySpan<double> wz,
                in global::MathematicalAlgorithms.Fields.Grid3 grid,
                in global::MathematicalAlgorithms.Transport.TransportOptions options,
                System.Span<double> fluxAudit) =>
                global::MathematicalAlgorithms.Transport.ConservativeRemap.Advect(
                    rho, phi, wx, wy, wz, in grid, in options, fluxAudit);

            /// <summary>稀疏输运：只更新活动集内的格；活动集为全格时与 <see cref="Advect"/> 逐位一致。</summary>
            public static void AdvectActive(
                System.Span<double> rho,
                System.Span<double> phi,
                System.ReadOnlySpan<double> wx,
                System.ReadOnlySpan<double> wy,
                System.ReadOnlySpan<double> wz,
                in global::MathematicalAlgorithms.Fields.Grid3 grid,
                in global::MathematicalAlgorithms.Transport.TransportOptions options,
                global::MathematicalAlgorithms.Transport.ActiveSet3 active,
                System.Span<double> fluxAudit) =>
                global::MathematicalAlgorithms.Transport.ConservativeRemap.AdvectActive(
                    rho, phi, wx, wy, wz, in grid, in options, active, fluxAudit);

            /// <summary>稀疏输运（带实体掩码）：掩码非零的格为不可穿透实体，面通量为零。</summary>
            public static void AdvectActive(
                System.Span<double> rho,
                System.Span<double> phi,
                System.ReadOnlySpan<double> wx,
                System.ReadOnlySpan<double> wy,
                System.ReadOnlySpan<double> wz,
                in global::MathematicalAlgorithms.Fields.Grid3 grid,
                in global::MathematicalAlgorithms.Transport.TransportOptions options,
                global::MathematicalAlgorithms.Transport.ActiveSet3 active,
                System.ReadOnlySpan<byte> blocked,
                System.Span<double> fluxAudit) =>
                global::MathematicalAlgorithms.Transport.ConservativeRemap.AdvectActive(
                    rho, phi, wx, wy, wz, in grid, in options, active, blocked, fluxAudit);

            public static double UpwindFaceFlux(double faceVelocity, double left, double right) =>
                global::MathematicalAlgorithms.Transport.FluxForm.UpwindFaceFlux(faceVelocity, left, right);

            public static double NetDivergence(double leftFlux, double rightFlux, double stepCm) =>
                global::MathematicalAlgorithms.Transport.FluxForm.NetDivergence(leftFlux, rightFlux, stepCm);

            public static global::MathematicalAlgorithms.Transport.ActiveSet3 CreateActiveSet(int capacity) =>
                new(capacity);

            /// <summary>构造守恒输运参数（时间步、CFL 子步上限、正性限幅）。</summary>
            public static global::MathematicalAlgorithms.Transport.TransportOptions CreateOptions(
                double dt, int maxCflSubsteps, bool positivityLimited) =>
                new(dt, maxCflSubsteps, positivityLimited);

            /// <summary>全网格速度死区：<c>|w| &lt; sleepSpeed</c> 的格三轴归零；返回清零格数。</summary>
            public static int Deadband(
                System.Span<double> wx,
                System.Span<double> wy,
                System.Span<double> wz,
                double sleepSpeed) =>
                global::MathematicalAlgorithms.Transport.VelocitySettle.Deadband(
                    wx, wy, wz, sleepSpeed);

            /// <summary>活动集内速度死区（只访问给定格）；返回清零格数。</summary>
            public static int DeadbandActive(
                System.Span<double> wx,
                System.Span<double> wy,
                System.Span<double> wz,
                System.ReadOnlySpan<int> cells,
                double sleepSpeed) =>
                global::MathematicalAlgorithms.Transport.VelocitySettle.DeadbandActive(
                    wx, wy, wz, cells, sleepSpeed);
        }

        #endregion

        #region 形状判定（Shapes）

        /// <summary>形状判定门面：球/盒包含与有符号距离。</summary>
        public static class Shapes
        {
            /// <summary>点是否在球内（用半径平方，避免重复开方）。</summary>
            public static bool SphereContainsSq(
                double px, double py, double pz,
                double cx, double cy, double cz, double radiusSq) =>
                global::MathematicalAlgorithms.Geometry.ShapePredicates.SphereContainsSq(
                    px, py, pz, cx, cy, cz, radiusSq);
        }

        #endregion

        #region 物质相（Substance）

        /// <summary>
        /// 物质相态判据门面：实体 / 松散 / 空气、支撑与唤醒的唯一口径。
        /// <para>实体 = <c>material ≠ 0 ∧ rho &gt; RhoMin ∧ phi &gt; SolidPhi</c>；
        /// 松散 = <c>material ≠ 0 ∧ rho &gt; RhoMin ∧ phi ≤ SolidPhi</c>（<c>phi = 0</c> 仍属松散相）；
        /// 空气 = <c>material = 0 ∨ rho ≤ RhoMin</c>，完整相不参与空气判定。</para>
        /// </summary>
        public static class Substance
        {
            /// <summary>完整相阈值：<c>phi</c> 高于它才视为整块实体。</summary>
            public const double SolidPhi =
                global::MathematicalAlgorithms.Transport.SubstancePhaseRules.SolidPhi;

            /// <summary>质量密度下限（kg/cm³）。</summary>
            public const double RhoMin =
                global::MathematicalAlgorithms.Transport.SubstancePhaseRules.RhoMin;

            /// <summary>是否整块实体。</summary>
            public static bool IsSolid(int material, double rho, double phi) =>
                global::MathematicalAlgorithms.Transport.SubstancePhaseRules.IsSolid(material, rho, phi);

            /// <summary>是否松散相（有材质、有质量、未成整块）。</summary>
            public static bool IsLoose(int material, double rho, double phi) =>
                global::MathematicalAlgorithms.Transport.SubstancePhaseRules.IsLoose(material, rho, phi);

            /// <summary>是否空气（无材质或无质量；<c>phiAir</c> 仅为 ABI 兼容，不再参与判定）。</summary>
            public static bool IsEmpty(int material, double rho, double phi, double phiAir) =>
                global::MathematicalAlgorithms.Transport.SubstancePhaseRules.IsEmpty(
                    material, rho, phi, phiAir);

            /// <summary>相态分类（空气 / 松散 / 整块）。</summary>
            public static global::MathematicalAlgorithms.Transport.SubstancePhase Classify(
                int material, double rho, double phi, double phiAir) =>
                global::MathematicalAlgorithms.Transport.SubstancePhaseRules.Classify(
                    material, rho, phi, phiAir);

            /// <summary>下方格是否支撑本格（只有整块实体传递支撑）。</summary>
            public static bool Supports(int belowMaterial, double belowRho, double belowPhi) =>
                global::MathematicalAlgorithms.Transport.SubstancePhaseRules.Supports(
                    belowMaterial, belowRho, belowPhi);

            /// <summary>松散格是否仍唤醒：无支撑 ∨ 速度高于停表阈值 ∨ 本步完整相变化超过阈值。</summary>
            public static bool IsAwake(
                bool supported, double speed, double phiDelta, double sleepSpeed, double phiEpsilon) =>
                global::MathematicalAlgorithms.Transport.SubstancePhaseRules.IsAwake(
                    supported, speed, phiDelta, sleepSpeed, phiEpsilon);
        }

        #endregion

        #region 连续介质（Continuum）

        /// <summary>连续介质门面：拉梅换算、应变/应力、损伤累积、冲击波包。</summary>
        public static class Continuum
        {
            public static void LameFromYoungPoisson(
                double e, double nu,
                out double lambda, out double mu, out double cp, out double cs) =>
                global::MathematicalAlgorithms.Continuum.Lame.FromYoungPoisson(
                    e, nu, out lambda, out mu, out cp, out cs);

            public static void LameFromYoungPoisson(
                double e, double nu, double density,
                out double lambda, out double mu, out double cp, out double cs) =>
                global::MathematicalAlgorithms.Continuum.Lame.FromYoungPoisson(
                    e, nu, density, out lambda, out mu, out cp, out cs);

            public static global::MathematicalAlgorithms.Continuum.Tensor3 Strain(
                System.ReadOnlySpan<double> gradU) =>
                global::MathematicalAlgorithms.Continuum.StrainStress.Strain(gradU);

            public static global::MathematicalAlgorithms.Continuum.Tensor3 Stress(
                in global::MathematicalAlgorithms.Continuum.Tensor3 eps, double lambda, double mu) =>
                global::MathematicalAlgorithms.Continuum.StrainStress.Stress(in eps, lambda, mu);

            public static double Work(
                in global::MathematicalAlgorithms.Continuum.Tensor3 sigma,
                in global::MathematicalAlgorithms.Continuum.Tensor3 eps) =>
                global::MathematicalAlgorithms.Continuum.StrainStress.Work(in sigma, in eps);

            public static double AccumulateDamage(double previous, double work, double capacity) =>
                global::MathematicalAlgorithms.Continuum.Damage.Accumulate(previous, work, capacity);

            public static double ShockPacketPsi(double r, double dt, double waveSpeed, double dampingSeconds) =>
                global::MathematicalAlgorithms.Continuum.ShockWave.PacketPsi(r, dt, waveSpeed, dampingSeconds);

            public static double ShockDirectionalWeight(
                double rx, double ry, double rz, double nx, double ny, double nz, double poisson) =>
                global::MathematicalAlgorithms.Continuum.ShockWave.DirectionalWeight(
                    rx, ry, rz, nx, ny, nz, poisson);

            public static double ShockRadialStress(
                double forceKgf, double directionalWeight, double radiusSq) =>
                global::MathematicalAlgorithms.Continuum.ShockWave.RadialStress(
                    forceKgf, directionalWeight, radiusSq);

            public static global::MathematicalAlgorithms.Continuum.Tensor3 ShockRadialStrain(
                in global::MathematicalAlgorithms.Geometry.Vec3d direction, double scalarStrain) =>
                global::MathematicalAlgorithms.Continuum.ShockWave.RadialStrain(in direction, scalarStrain);

            /// <summary>竖向自重链：只累计荷载，不判强度（附着求解用）。</summary>
            public static void AccumulateVertical(
                System.ReadOnlySpan<byte> solid,
                int originX, int originY, int originZ,
                int sizeX, int sizeY, int sizeZ,
                global::MathematicalAlgorithms.Continuum.IVerticalLoadField field,
                System.Span<int> load) =>
                global::MathematicalAlgorithms.Continuum.LoadChain.AccumulateVertical(
                    solid, originX, originY, originZ, sizeX, sizeY, sizeZ, field, load);

            /// <summary>竖向自重链：累计荷载并写超载标记（<paramref name="overload"/> 只在超载格写 1）。</summary>
            public static void AccumulateVertical(
                System.ReadOnlySpan<byte> solid,
                int originX, int originY, int originZ,
                int sizeX, int sizeY, int sizeZ,
                global::MathematicalAlgorithms.Continuum.IVerticalLoadField field,
                System.Span<int> load,
                System.Span<byte> overload) =>
                global::MathematicalAlgorithms.Continuum.LoadChain.AccumulateVertical(
                    solid, originX, originY, originZ, sizeX, sizeY, sizeZ, field, load, overload);

            /// <summary>水平足印 = max(下限, sizeX*sizeZ)（cm²）。</summary>
            public static double StrengthFootprint(double sizeX, double sizeZ) =>
                global::MathematicalAlgorithms.Continuum.StrengthGate.Footprint(sizeX, sizeZ);

            /// <summary>支撑应力 =（上方已承载 + 本构件自重）/ 接触面积；面积 ≤0 返回 +∞。</summary>
            public static double StrengthStress(double carried, double selfMass, double contactArea) =>
                global::MathematicalAlgorithms.Continuum.StrengthGate.Stress(carried, selfMass, contactArea);

            /// <summary>允许应力 = 构件强度 × 安全系数。</summary>
            public static double StrengthAllowed(double strength, double safetyFactor) =>
                global::MathematicalAlgorithms.Continuum.StrengthGate.Allowed(strength, safetyFactor);

            /// <summary>通过判据 = <c>!(stress &gt; allowed)</c>。</summary>
            public static bool StrengthPasses(double stress, double allowed) =>
                global::MathematicalAlgorithms.Continuum.StrengthGate.Passes(stress, allowed);

            /// <summary>承重判据 = 强度为正且荷载不超过强度。</summary>
            public static bool StrengthHolds(double load, double strength) =>
                global::MathematicalAlgorithms.Continuum.StrengthGate.Holds(load, strength);

            /// <summary>支撑比判据 = <c>!(supportArea &lt; minRatio * footprint)</c>。</summary>
            public static bool StrengthMeetsSupportRatio(double supportArea, double footprint, double minRatio) =>
                global::MathematicalAlgorithms.Continuum.StrengthGate.MeetsSupportRatio(
                    supportArea, footprint, minRatio);

            /// <summary>附着横向一步代价 = <c>ceil(load/cohesion)</c>，下限 1；无附着或超上限返回 <paramref name="cap"/>。</summary>
            public static int StrengthCeilDivide(int load, int cohesion, int cap) =>
                global::MathematicalAlgorithms.Continuum.StrengthGate.CeilDivide(load, cohesion, cap);
        }

        #endregion

        #region 求解器（Solvers）

        /// <summary>求解器门面：确定性 Eikonal、接触 LCP、共轭梯度。</summary>
        public static class Solvers
        {
            public static void EikonalSolve(
                System.ReadOnlySpan<byte> passable,
                in global::MathematicalAlgorithms.Fields.Grid3 grid,
                System.ReadOnlySpan<int> seeds,
                System.Span<double> distance) =>
                global::MathematicalAlgorithms.Solvers.Eikonal.Solve(passable, in grid, seeds, distance);

            public static int LcpSolve(
                System.ReadOnlySpan<double> mass,
                System.ReadOnlySpan<double> vn,
                System.Span<double> impulse,
                int maxIterations,
                double tolerance) =>
                global::MathematicalAlgorithms.Solvers.Lcp.Solve(
                    mass, vn, impulse, maxIterations, tolerance);

            public static int ConjugateGradientSolve(
                System.ReadOnlySpan<double> b,
                System.Span<double> x,
                global::MathematicalAlgorithms.Solvers.SpanMultiply multiply,
                int maxIterations,
                double tolerance) =>
                global::MathematicalAlgorithms.Solvers.ConjugateGradient.Solve(
                    b, x, multiply, maxIterations, tolerance);

            /// <summary>有界加权可达（横向每步代价逐格给出）。</summary>
            public static void PropagateReach(
                System.ReadOnlySpan<byte> passable,
                System.ReadOnlySpan<int> horizontalStepCost,
                in global::MathematicalAlgorithms.Spatial.VoxelGridShape shape,
                System.ReadOnlySpan<int> seeds,
                int maxCost,
                System.Span<int> cost,
                System.Span<int> queue,
                System.Span<int> stack) =>
                global::MathematicalAlgorithms.Solvers.WeightedReach.Propagate(
                    passable, horizontalStepCost, in shape, seeds, maxCost, cost, queue, stack);

            /// <summary>有界加权可达（横向每步固定代价）。</summary>
            public static void PropagateReach(
                System.ReadOnlySpan<byte> passable,
                int horizontalStepCost,
                in global::MathematicalAlgorithms.Spatial.VoxelGridShape shape,
                System.ReadOnlySpan<int> seeds,
                int maxCost,
                System.Span<int> cost,
                System.Span<int> queue,
                System.Span<int> stack) =>
                global::MathematicalAlgorithms.Solvers.WeightedReach.Propagate(
                    passable, horizontalStepCost, in shape, seeds, maxCost, cost, queue, stack);

            /// <summary>多源 6 邻接可达集（byte 位图）。返回实际出队格数。</summary>
            public static int Reach6(
                in global::MathematicalAlgorithms.Spatial.VoxelGridShape shape,
                System.ReadOnlySpan<byte> passable,
                System.ReadOnlySpan<int> seeds,
                System.Span<byte> reached,
                System.Span<int> queue) =>
                global::MathematicalAlgorithms.Solvers.GridConnectivity.Reach6(
                    in shape, passable, seeds, reached, queue);

            /// <summary>多源 6 邻接可达集（int 位图，0 = 不通）。返回实际出队格数。</summary>
            public static int Reach6(
                in global::MathematicalAlgorithms.Spatial.VoxelGridShape shape,
                System.ReadOnlySpan<int> passable,
                System.ReadOnlySpan<int> seeds,
                System.Span<byte> reached,
                System.Span<int> queue) =>
                global::MathematicalAlgorithms.Solvers.GridConnectivity.Reach6(
                    in shape, passable, seeds, reached, queue);

            /// <summary>在给定格集上做 6 邻接连通分量标号，返回分量数。</summary>
            public static int LabelComponents6(
                in global::MathematicalAlgorithms.Spatial.VoxelGridShape shape,
                System.ReadOnlySpan<byte> mask,
                System.ReadOnlySpan<int> cells,
                System.Span<int> labels,
                System.Span<int> queue) =>
                global::MathematicalAlgorithms.Solvers.GridConnectivity.LabelComponents6(
                    in shape, mask, cells, labels, queue);

            /// <summary>稀疏版：只在给定格集上重置标签，不做整卷 Fill(-1)。</summary>
            public static int LabelComponents6Cells(
                in global::MathematicalAlgorithms.Spatial.VoxelGridShape shape,
                System.ReadOnlySpan<byte> mask,
                System.ReadOnlySpan<int> cells,
                System.Span<int> labels,
                System.Span<int> queue) =>
                global::MathematicalAlgorithms.Solvers.GridConnectivity.LabelComponents6Cells(
                    in shape, mask, cells, labels, queue);
        }

        #endregion

        #region 积分与审计（Integration）

        /// <summary>积分门面：质量积分、边界通量、输运残差、相对误差、子格求积与分辨率转换。</summary>
        public static class Integration
        {
            public static double Mass(
                System.ReadOnlySpan<double> rho,
                in global::MathematicalAlgorithms.Fields.Grid3 grid) =>
                global::MathematicalAlgorithms.Integration.MassAudit.Integral(rho, in grid);

            public static double BoundaryFlux(System.ReadOnlySpan<double> fluxAudit) =>
                global::MathematicalAlgorithms.Integration.MassAudit.BoundaryFlux(fluxAudit);

            public static double RelativeError(double before, double after, double flux) =>
                global::MathematicalAlgorithms.Integration.MassAudit.RelativeError(before, after, flux);

            public static double CellIntegral(double centerValue, in global::MathematicalAlgorithms.Fields.Grid3 grid) =>
                global::MathematicalAlgorithms.Integration.Quadrature.CellIntegral(centerValue, in grid);

            /// <summary>本次输运的总质量残差（<c>fluxAudit</c> 槽 1）。</summary>
            public static double Residual(System.ReadOnlySpan<double> fluxAudit) =>
                global::MathematicalAlgorithms.Integration.MassAudit.Residual(fluxAudit);

            /// <summary>细→粗体积积分限制（要求细格定义域覆盖粗格定义域）。</summary>
            public static void Restrict(
                System.ReadOnlySpan<double> fine,
                in global::MathematicalAlgorithms.Fields.Grid3 fineGrid,
                System.Span<double> coarse,
                in global::MathematicalAlgorithms.Fields.Grid3 coarseGrid) =>
                global::MathematicalAlgorithms.Integration.Quadrature.Restrict(
                    fine, in fineGrid, coarse, in coarseGrid);

            /// <summary>粗→细三线性铺展（域外按夹取）。</summary>
            public static void Prolongate(
                System.ReadOnlySpan<double> coarse,
                in global::MathematicalAlgorithms.Fields.Grid3 coarseGrid,
                System.Span<double> fine,
                in global::MathematicalAlgorithms.Fields.Grid3 fineGrid) =>
                global::MathematicalAlgorithms.Integration.Quadrature.Prolongate(
                    coarse, in coarseGrid, fine, in fineGrid);
        }

        #endregion
    }
}
