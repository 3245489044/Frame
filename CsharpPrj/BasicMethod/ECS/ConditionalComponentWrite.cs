#nullable enable

using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;

namespace ECS.Core
{
    /// <summary>
    /// 条件写入：组件值与其待写值逐字段全等则不写，不等才写。
    /// <para>比较字段清单不手写：<see cref="ComponentFieldEquality{T}"/> 在首次使用时反射枚举 <c>T</c> 的全部实例字段并编译比较器，
    /// 故组件新增字段会自动进入比较——不存在「新增字段忘了加进比较 ⇒ 值变了写入却被跳过且无报错」的形态。</para>
    /// <para>边界（不满足即不得使用本入口）：引用类型字段按 <see cref="EqualityComparer{T}.Default"/> 比较
    /// （string 为 ordinal；数组 / 未重写 <c>Equals</c> 的类是引用相等，不是内容相等）。</para>
    /// </summary>
    public static class ConditionalComponentWrite
    {
        /// <summary>
        /// 组件已存在且逐字段等于 <paramref name="component"/> ⇒ 零写入并返回 <c>false</c>；否则 AddOrSet 并返回 <c>true</c>。
        /// <para>组件不存在时必然写入并返回 <c>true</c>（与 <see cref="EntityManager.AddOrSetComponent{T}"/> 的 Add 分支一致）。</para>
        /// </summary>
        public static bool AddOrSetComponentIfChanged<T>(this EntityManager entityManager, TConfig.ECS.Entity entity, in T component)
            where T : struct, TConfig.ECS.IComponent
        {
            if (entityManager is null)
                throw new ArgumentNullException(nameof(entityManager));

            if (entityManager.TryGetComponent<T>(entity, out var current)
                && ComponentFieldEquality<T>.AreEqual(in current, in component))
            {
                return false;
            }

            entityManager.AddOrSetComponent(entity, component);
            return true;
        }
    }

    /// <summary>
    /// 按实例字段自动生成的等值比较器：每个 <typeparamref name="T"/> 只编译一次，之后仅一次委托调用（不再反射）。
    /// </summary>
    internal static class ComponentFieldEquality<T> where T : struct
    {
        private static readonly Func<T, T, bool> Compare = Build();

        internal static bool AreEqual(in T left, in T right) => Compare(left, right);

        private static Func<T, T, bool> Build()
        {
            var left = Expression.Parameter(typeof(T), "left");
            var right = Expression.Parameter(typeof(T), "right");
            Expression body = Expression.Constant(true);

            foreach (var field in typeof(T).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                var comparerType = typeof(EqualityComparer<>).MakeGenericType(field.FieldType);
                var comparer = Expression.Property(null, comparerType.GetProperty(nameof(EqualityComparer<object>.Default))!);
                var equals = comparerType.GetMethod(nameof(EqualityComparer<object>.Equals), new[] { field.FieldType, field.FieldType })!;

                body = Expression.AndAlso(
                    body,
                    Expression.Call(comparer, equals, Expression.Field(left, field), Expression.Field(right, field)));
            }

            return Expression.Lambda<Func<T, T, bool>>(body, left, right).Compile();
        }
    }
}
