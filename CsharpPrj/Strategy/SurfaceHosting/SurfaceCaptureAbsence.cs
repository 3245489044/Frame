#nullable enable

using System;
using System.Text;

namespace Strategy.SurfaceHosting;

/// <summary>
/// 「本拍无采集输入」的**封闭原因集**：端口只能给出这几个成员，后缀只能是成员名的机械派生。
/// <para>为什么不用自由字符串：原因码一旦可以是任意拼写，判据就无法聚合，也无法与日志/健康行的
/// 同一字段对账；而「null 表示未知」会造出第三态（未知 / 空串 / 已给），把「没上报」和「上报为空」
/// 混成同一件事。这里用 <see cref="NotAttempted"/> 显式承担「没有尝试」，不留第三态。</para>
/// <para>这是**采集缺席**的原因，不是**窗口可用性**的判定：<see cref="WindowDisposed"/> 只陈述
/// 「窗体已释放」，不陈述「窗口不存在/不可用」——本段没有任何代码检测过窗口存在性。</para>
/// </summary>
public enum SurfaceCaptureAbsence
{
    /// <summary>封送在途超过上界被放弃（本拍没有等到执行机会）。</summary>
    MarshalTimeout,

    /// <summary>采集体执行完成但没有产出输入（例如采不到任何卡片）。</summary>
    CaptureEmpty,

    /// <summary>窗体已释放/正在释放（采集入口直接返回）。</summary>
    WindowDisposed,

    /// <summary>本拍根本没有发起采集（未到采集时机 / 入口未进入）。</summary>
    NotAttempted,
}

/// <summary>枚举到受控 token 的**唯一**映射（机械派生，禁手写第二份表）。</summary>
public static class SurfaceCaptureAbsenceTokens
{
    /// <summary><c>MarshalTimeout</c> ⇒ <c>marshal-timeout</c>（大写字母前加连字符并全小写）。</summary>
    public static string ToToken(this SurfaceCaptureAbsence reason)
    {
        var name = reason.ToString();
        if (name.Length == 0) return "not-attempted";

        var builder = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var ch = name[i];
            if (char.IsUpper(ch))
            {
                if (i > 0) builder.Append('-');
                builder.Append(char.ToLowerInvariant(ch));
            }
            else
            {
                builder.Append(ch);
            }
        }

        return builder.ToString();
    }
}
