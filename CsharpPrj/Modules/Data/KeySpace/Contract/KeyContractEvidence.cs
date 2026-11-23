using System;
using System.Collections.Generic;
using System.Linq;
using Modules.Declaration;

namespace Modules.KeySpace.Contract;

/// <summary>
/// 闭合判定所需的证据包：四面快照 + 三类补充证据。
/// <para>补充证据为空 ⇒ 对应判据 ⊥（不可判定），不降级为 pass。</para>
/// </summary>
public sealed class KeyContractEvidence
{
    private readonly List<KeyFaceSnapshot> _faces;

    public KeyContractEvidence(
        IReadOnlyList<KeyFaceSnapshot> faces,
        ImplementationKeyIndex? signatures = null,
        IReadOnlyCollection<string>? judgedCriteria = null,
        IReadOnlyDictionary<KeySpaceId, IReadOnlyCollection<string>>? consumers = null)
    {
        ArgumentNullException.ThrowIfNull(faces);

        _faces = new List<KeyFaceSnapshot>(faces.Count);
        var seen = new HashSet<ClosureFace>();
        foreach (var face in faces)
        {
            ArgumentNullException.ThrowIfNull(face);
            if (!seen.Add(face.Face))
            {
                throw new InvalidOperationException($"面快照重复：{face.Face}");
            }

            _faces.Add(face);
        }

        Signatures = signatures;
        JudgedCriteria = judgedCriteria;
        Consumers = consumers;
    }

    public IReadOnlyList<KeyFaceSnapshot> Faces => _faces;

    /// <summary>R4 输入：按函数名登记的签名集合（空 ⇒ R4 ⊥）。</summary>
    public ImplementationKeyIndex? Signatures { get; }

    /// <summary>R5 输入：已实现的判据标识集合（空 ⇒ R5 ⊥）。</summary>
    public IReadOnlyCollection<string>? JudgedCriteria { get; }

    /// <summary>R6 输入：各空间键的非观测消费点（空 ⇒ R6 ⊥）。</summary>
    public IReadOnlyDictionary<KeySpaceId, IReadOnlyCollection<string>>? Consumers { get; }

    public KeyFaceSnapshot? Face(ClosureFace face)
        => _faces.FirstOrDefault(snapshot => snapshot.Face == face);
}
