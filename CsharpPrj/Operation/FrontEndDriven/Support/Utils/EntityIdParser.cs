
#nullable enable

using TConfig.ECS;

namespace FrontEndDriven.Shared.Utils;

public static class EntityIdParser
{
    public static bool TryParse(string str, out Entity entity)
    {
        // 解析失败时给出 Entity.Invalid（而不是 default=(0,0)）：后者是合法实体，
        // 一旦调用方忽略 bool 就会把「解析失败」当成「命中 0 号实体」——残余风险清零，且所有现有调用点都先判 bool，
        // 故不改变任何既有语义。
        entity = Entity.Invalid;
        if (string.IsNullOrEmpty(str))
            return false;

        if (str.StartsWith("Entity(") && str.EndsWith(")"))
        {
            var inner = str[7..^1];
            var parts = inner.Split(':');
            if (parts.Length == 2 &&
                int.TryParse(parts[0], out var id) &&
                int.TryParse(parts[1], out var version))
            {
                entity = new Entity(id, version);
                return true;
            }
        }

        return false;
    }

}
