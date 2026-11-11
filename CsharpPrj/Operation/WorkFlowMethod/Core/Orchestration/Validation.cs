#region USINGS
using System;
using GraphFramework.Models;
using System.Collections.Generic;
using System.Linq;
using Modules.Transformers;
using Share.LogicComposition.Abstractions;
using Share.LogicComposition.DefaultImplementations;
using Share.LogicComposition.Models;
using WorkFlowMethod.GraphFramework.Services;
using WorkFlowMethod.Skeletons.NodeProcess.Models;
using ValidationResult = Share.LogicComposition.Models.ValidationResult;
#endregion

namespace WorkFlowMethod.Orchestration.Config
{
    public static class ModularValidator
    {
        /// <summary>
        /// 运行框架校验器并把「规则失败」提升为 Error。
        /// 框架 <see cref="DefaultCompositionValidator"/> 只把规则失败记成 Warning（IsValid 恒 true），
        /// 这里作为模块内唯一出口，保证默认结论是「未通过」。
        /// </summary>
        private static ValidationResult Run(DefaultCompositionValidator validator, CompositionValidationContext ctx)
        {
            var result = validator.Validate(ctx);
            foreach (var warning in result.Warnings)
                result.AddError(warning);

            return result;
        }

        private static List<Validator<CompositionValidationContext>> BaseRules() => new()
        {
            new("ContextNotNull", ctx => ctx != null, "验证上下文不能为 null"),
            new("OperationTypeSpecified", ctx => ctx != null && !string.IsNullOrWhiteSpace(ctx.OperationType), "操作类型未指定")
        };

        /// <summary>链校验：键缺失 / 类型不符 / 空链 一律不通过（缺键不是通过）。</summary>
        private static DefaultCompositionValidator CreateChainValidator()
        {
            var rules = BaseRules();
            rules.Add(new("WorkflowChainNotEmpty", ctx =>
            {
                if (ctx?.CustomRules == null) return false;
                if (!ctx.CustomRules.TryGetValue("Chain<string, NodeConfig>", out var chainObj)) return false;
                return chainObj is Chain<string, NodeConfig> chain
                       && chain.AllNodes != null
                       && chain.AllNodes.Count > 0;
            }, "工作流链为空或未提供（Chain<string, NodeConfig>）"));

            return new DefaultCompositionValidator(rules);
        }

        private static DefaultCompositionValidator CreateConnectionsValidator()
        {
            var rules = BaseRules();
            rules.Add(new("ConnectionsValid", ctx =>
            {
                if (ctx?.CustomRules == null) return false;
                if (!ctx.CustomRules.TryGetValue("Connections", out var connectionsObj)) return false;
                if (connectionsObj is not IEnumerable<WorkflowConnection<string, string>> connections) return false;

                foreach (var connection in connections)
                {
                    if (connection is null) return false;
                    if (string.IsNullOrWhiteSpace(connection.FromNode)) return false;
                    if (string.IsNullOrWhiteSpace(connection.ToNode)) return false;
                }

                return true;
            }, "连接列表无效或未提供：连接项为空或起止节点未指定"));

            return new DefaultCompositionValidator(rules);
        }

        private static DefaultCompositionValidator CreateInsertPositionValidator()
        {
            var rules = BaseRules();
            rules.Add(new("ConnectionPositionValid", ctx =>
            {
                if (ctx?.CustomRules == null) return false;
                if (!ctx.CustomRules.TryGetValue("ConnectionPosition", out var posObj)) return false;
                return posObj is ConnectionPositionInfo<string> pos
                       && (pos.InsertAfterNodeCallkey != null || pos.InsertBeforeNodeCallkey != null);
            }, "插入位置信息无效或未提供，需要指定 InsertAfterNodeCallkey 或 InsertBeforeNodeCallkey"));

            return new DefaultCompositionValidator(rules);
        }

        private static DefaultCompositionValidator CreateConfigValidator()
        {
            var rules = BaseRules();
            rules.Add(new("ChainConfigNotNull", ctx =>
            {
                if (ctx?.CustomRules == null) return false;
                if (!ctx.CustomRules.TryGetValue("ChainConfig", out var configObj)) return false;
                return configObj is ChainConfig config
                       && config.Chains != null
                       && config.Chains.Count > 0;
            }, "链配置为空或未提供（ChainConfig）"));

            return new DefaultCompositionValidator(rules);
        }

        private static void ValidateNotEmpty<T>(IEnumerable<T> collection, string paramName)
        {
            var list = collection?.ToList() ?? new List<T>();
            global::GraphFramework.Helpers.Guard.AgainstNullOrEmpty(list, paramName);
        }

        public static class WorkflowValidator
        {
            public static ValidationResult ValidateWorkflowChain(Chain<string, NodeConfig> chain)
            {
                var validator = CreateChainValidator();
                var ctx = new CompositionValidationContext
                {
                    OperationType = "WorkflowValidation",
                    SourceDescription = "WorkflowChain",
                    TargetDescription = "Chain<string, NodeConfig>",
                    CustomRules = new Dictionary<string, object> { ["Chain<string, NodeConfig>"] = chain }
                };
                return Run(validator, ctx);
            }

            public static void ValidateNodeListNotEmpty(List<NodeConfig> nodes) =>
                ValidateNotEmpty(nodes, nameof(nodes));

            public static void ValidateNodeExists(string callkey, Dictionary<string, NodeConfig> nodeCache)
            {
                global::GraphFramework.Helpers.Guard.AgainstNullOrEmpty(callkey, nameof(callkey));
                global::GraphFramework.Helpers.Guard.AgainstNull(nodeCache, nameof(nodeCache));
                if (!nodeCache.ContainsKey(callkey))
                    throw new ArgumentException($"未找到节点: {callkey}");
            }
        }

        public static class ConnectionValidator
        {
            public static ValidationResult ValidateWorkflowConnections(List<WorkflowConnection<string, string>> connections)
            {
                if (connections is null || connections.Count == 0)
                {
                    var empty = new ValidationResult();
                    empty.AddError("连接列表为空");
                    return empty;
                }

                var validator = CreateConnectionsValidator();
                var ctx = new CompositionValidationContext
                {
                    OperationType = "ConnectionValidation",
                    SourceDescription = "WorkflowConnections",
                    TargetDescription = "ConnectionList",
                    CustomRules = new Dictionary<string, object> { ["Connections"] = connections }
                };
                return Run(validator, ctx);
            }

            public static ValidationResult ValidateInsertOperation(ConnectionPositionInfo<string> pos)
            {
                var validator = CreateInsertPositionValidator();
                var ctx = new CompositionValidationContext
                {
                    OperationType = "InsertOperation",
                    SourceDescription = "InsertPosition",
                    TargetDescription = "ConnectionPositionInfo",
                    CustomRules = new Dictionary<string, object> { ["ConnectionPosition"] = pos }
                };
                return Run(validator, ctx);
            }

            /// <summary>
            /// 链连通性判据的唯一实现（环 / 悬空 / 键重复）。
            /// 返回通道只有一种：<see cref="ValidationResult"/>；抛异常入口只是它的适配器。
            /// </summary>
            public static ValidationResult ValidateChainConnectivityResult(Chain<string, NodeConfig> chain)
            {
                if (chain == null)
                {
                    var nullResult = new ValidationResult();
                    nullResult.AddError("链为 null");
                    return nullResult;
                }

                if (chain.AllNodes == null || chain.AllNodes.Count == 0)
                {
                    var emptyResult = new ValidationResult();
                    emptyResult.AddError("链节点列表为空");
                    return emptyResult;
                }

                // 环/悬空/键重复判据唯一算法 = 框架 NodeSpecValidator.ValidateChains（治 P19）；
                // 入口/出口存在性不在本方法既有口径内，故不参与判定（requireEntry/Exit=false）。
                var report = NodeChainDocuments.ChainValidator.ValidateChains(
                    new[] { NodeChainDocuments.FromChain(chain) },
                    requireEntry: false,
                    requireExit: false);

                var result = new ValidationResult();
                foreach (var violation in report.Errors)
                    result.AddError(violation.Message);

                return result;
            }

            /// <summary>抛异常适配器：失败即 <see cref="InvalidOperationException"/>（与既有调用约定一致）。</summary>
            public static void ValidateChainConnectivity(Chain<string, NodeConfig> chain)
            {
                var result = ValidateChainConnectivityResult(chain);
                if (!result.IsValid)
                    throw new InvalidOperationException(result.GetErrorString());
            }
        }

        public static class ConfigValidator
        {
            public static ValidationResult ValidateChainConfig(ChainConfig config)
            {
                var validator = CreateConfigValidator();
                var ctx = new CompositionValidationContext
                {
                    OperationType = "ConfigValidation",
                    SourceDescription = "ChainConfig",
                    TargetDescription = "Config",
                    CustomRules = new Dictionary<string, object> { ["ChainConfig"] = config }
                };
                return Run(validator, ctx);
            }
        }
    }
}

