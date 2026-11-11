#region USINGS
using System;
using System.Collections.Generic;
using System.Linq;
using GraphFoundation.Abstractions;
using GraphFramework;
using GraphFramework.Models;
using WorkFlowMethod.Skeletons.NodeProcess.Models;
using GraphFramework.Snapshots;
#endregion

namespace WorkFlowMethod.GraphFramework.Services
{
    public class GraphValidator
    {
        /// <summary>
        /// 链连通性校验（环 / 悬空 / 键重复）：判据唯一实现见
        /// <see cref="WorkFlowMethod.Orchestration.Config.ModularValidator.ConnectionValidator.ValidateChainConnectivityResult"/>，
        /// 本方法只做结果类型转换（不再复制算法）。
        /// </summary>
        public static Infrastructure.ValidationResult ValidateChainConnectivity(Chain<string, NodeConfig> chain)
        {
            var result = WorkFlowMethod.Orchestration.Config.ModularValidator.ConnectionValidator
                .ValidateChainConnectivityResult(chain);

            return result.IsValid
                ? Infrastructure.ValidationResult.Success()
                : Infrastructure.ValidationResult.Failure(result.GetErrorString());
        }

        public static Infrastructure.ValidationResult Validate(IGraph<string, NodeConfig, object> graph)
        {
            if (graph == null)
                return Infrastructure.ValidationResult.Failure("图为 null");

            var result = GraphFrameworkUsage.ValidateGraph(graph);

            return result.IsValid
                ? Infrastructure.ValidationResult.Success()
                : Infrastructure.ValidationResult.Failure(result.ErrorMessage ?? "图验证失败");
        }

        public static Infrastructure.ValidationResult ValidateSnapshot(GraphSnapshot<string, NodeConfig, object> snapshot)
        {
            if (snapshot == null)
                return Infrastructure.ValidationResult.Failure("快照为 null");

            snapshot.Validate(out var errors);
            return errors.Count == 0
                ? Infrastructure.ValidationResult.Success()
                : Infrastructure.ValidationResult.Failure(string.Join("; ", errors));
        }
    }
}
