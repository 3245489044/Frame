#region USINGS
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
#endregion

namespace MathematicalAlgorithms
{
    public class MatrixCalculator : IMatrixCalculator
    {
        private readonly ConcurrentDictionary<string, object> _algorithms = new();
        private bool _disposed;

        public async Task<MatrixResult> ComputeAsync<TInput>(
            string algorithmName,
            TInput input,
            MatrixComputationConfig config = null,
            IProgress<ComputationProgress> progress = null,
            CancellationToken cancellationToken = default)
        {
            var algorithm = GetAlgorithm<TInput>(algorithmName);
            return await algorithm.ComputeAsync(
                input,
                config ?? MatrixComputationConfig.Default,
                progress,
                cancellationToken);
        }

        public void RegisterAlgorithm<TInput>(string name, IMatrixAlgorithm<TInput> algorithm)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Algorithm name cannot be null or empty", nameof(name));

            _algorithms[name] = algorithm ?? throw new ArgumentNullException(nameof(algorithm));
        }

        public bool HasAlgorithm(string name) => _algorithms.ContainsKey(name);
        public IReadOnlyCollection<string> GetAlgorithmNames() => _algorithms.Keys.ToArray();

        private IMatrixAlgorithm<TInput> GetAlgorithm<TInput>(string name)
        {
            if (!_algorithms.TryGetValue(name, out var algorithm))
                throw new KeyNotFoundException($"Algorithm '{name}' not found");

            if (algorithm is IMatrixAlgorithm<TInput> typedAlgorithm)
                return typedAlgorithm;

            throw new InvalidCastException($"Algorithm '{name}' has incorrect type");
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _algorithms.Clear();
                _disposed = true;
            }
            GC.SuppressFinalize(this);
        }
    }
}
