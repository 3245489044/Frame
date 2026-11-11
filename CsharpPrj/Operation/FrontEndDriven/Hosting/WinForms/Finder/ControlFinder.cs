﻿
#nullable enable

using FrameworkAbstractions.Utilities;
using FrontEndDriven.Container;
using Share.ControlLookup;

namespace FrontEndDriven.Finder
{
    public class RecursionPolicy
    {
        public int MaxDepth { get; set; }

        public static RecursionPolicy Default => new();

        public static RecursionPolicy DirectChildren => new() { MaxDepth = 1 };
    }

    public static class ControlFinder
    {
        #region 基于 ControlTraverser 的查找（控件树遍历单源）

        // D-12：原 TreeWalker<Control> 第二套遍历已删除，统一走 Share.ControlLookup.ControlTraverser。
        // 差异说明：TreeWalker 默认 IncludeRoot=true，ControlTraverser 不含根自身 ⇒ 这里显式先判根，保持原语义。

        public static T? FindByType<T>(Control root) where T : Control
        {
            if (root == null) return null;
            if (root is T self) return self;
            return ControlTraverser.FindFirst(root, c => c is T) as T;
        }

        public static Control? Find(Control root, Func<Control, bool> predicate)
        {
            if (root == null || predicate == null) return null;
            if (predicate(root)) return root;
            return ControlTraverser.FindFirst(root, predicate);
        }

        public static List<Control> FindAll(Control root, Func<Control, bool> predicate)
        {
            if (root == null || predicate == null) return new List<Control>();

            var results = predicate(root) ? new List<Control> { root } : new List<Control>();
            results.AddRange(ControlTraverser.FindAll(root, predicate));
            return results;
        }

        public static List<T> FindAllByType<T>(Control root) where T : Control
        {
            if (root == null) return new List<T>();

            var results = root is T self ? new List<T> { self } : new List<T>();
            results.AddRange(ControlTraverser.FindAll(root, c => c is T).Cast<T>());
            return results;
        }

        #endregion

        #region 支持 RecursionPolicy 的查找（基于 TreeWalker）

        public static Control? FindDirectChild(Control parent, string name)
        {
            if (parent == null || string.IsNullOrEmpty(name)) return null;
            return parent.Controls.ContainsKey(name) ? parent.Controls[name] : null;
        }

        public static Control? FindRecursive(Control parent, string name, RecursionPolicy? policy = null)
        {
            if (parent == null || string.IsNullOrEmpty(name)) return null;
            policy ??= RecursionPolicy.Default;

            // 按名递归深搜统一到 Share.ControlLookup.ControlTraverser（Controls.Find(name,true) / 显式栈 DFS），
            // 消除与框架遍历的双轨（RecursionPolicy.MaxDepth → ControlTraverser.maxDepth 对齐）。
            return Share.ControlLookup.ControlTraverser.FindByName(parent, name, policy.MaxDepth);
        }

        public static T? FindByType<T>(Control parent, string? name = null,
            RecursionPolicy? policy = null) where T : Control
        {
            if (parent == null) return null;
            policy ??= RecursionPolicy.Default;

            // 统一到 ControlTraverser（不含根自身，与旧 BuildTraversalOptions(IncludeRoot=false) 语义一致）
            return Share.ControlLookup.ControlTraverser.FindFirst(
                c => c is T && (name == null || c.Name == name), parent, policy.MaxDepth) as T;
        }

        public static Control? FindByPredicate(Control parent, Func<Control, bool> predicate,
            RecursionPolicy? policy = null)
        {
            if (parent == null || predicate == null) return null;
            policy ??= RecursionPolicy.Default;

            return Share.ControlLookup.ControlTraverser.FindFirst(predicate, parent, policy.MaxDepth);
        }

        public static List<Control> FindAll(Control parent, string name,
            RecursionPolicy? policy = null)
        {
            if (parent == null || string.IsNullOrEmpty(name)) return new List<Control>();
            policy ??= RecursionPolicy.Default;

            return Share.ControlLookup.ControlTraverser.FindAll(c => c.Name == name, parent, policy.MaxDepth);
        }

        #endregion

        #region 祖先链工具（统一到 ControlTraverser）

        public static EcsConfigContainer? FindNearestConfigContainer(Control control)
        {
            if (control == null) return null;
            // 不含自身（ControlTraverser.FindNearestAncestor 含自身）⇒ 从 Parent 起找；
            // 与原 TreePathFinder.FindNearestAncestor 的「不含自身」语义一致。
            return ControlTraverser.FindNearestAncestor(control.Parent, c => c is EcsConfigContainer)
                as EcsConfigContainer;
        }

        public static bool IsWithinDepth(Control root, Control target, int maxDepth)
        {
            if (root == null || target == null) return false;

            // 深度差（target 自身不计入）< maxDepth，且必须是后代（排除同深兄弟/祖先误判）。
            var hop = ControlTraverser.GetDepth(target) - ControlTraverser.GetDepth(root);
            return hop < maxDepth && ControlTraverser.IsDescendantOf(target, root);
        }

        #endregion

        #region 跨 Form 查找（整合 WinFormsCommandEngine 的手写遍历逻辑）

        /// <summary>
        /// 窗体名匹配唯一实现（S8/S9）：Name 或 Text 任一命中即算（OrdinalIgnoreCase）。
        /// 两个 finder 的 FindInForm 必须共用本函数，禁止各自再写一份大小写口径。
        /// </summary>
        public static bool MatchesFormName(Form form, string formName)
            => form != null
               && (string.Equals(form.Name, formName, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(form.Text, formName, StringComparison.OrdinalIgnoreCase));

        public static bool ForEachOpenFormSafe(Func<Form, bool> formAction)
        {
            return SafeEnumerator.ForEachSafe<Form>(
                Application.OpenForms,
                formAction,
                isValid: form => !form.IsDisposed);
        }

        public static Control? FindAcrossForms(
            Func<Form, bool> formMatcher,
            Func<Form, Control?> controlLookup)
        {
            Control? result = null;
            ForEachOpenFormSafe(form =>
            {
                if (formMatcher(form))
                {
                    var found = controlLookup(form);
                    if (found != null)
                    {
                        result = found;
                        return true;
                    }
                }
                return false;
            });
            return result;
        }

        public static Control? FindAcrossOpenForms(string controlName, RecursionPolicy? policy = null)
        {
            if (string.IsNullOrEmpty(controlName)) return null;
            policy ??= RecursionPolicy.Default;

            return FindAcrossForms(
                formMatcher: form => form.Visible,
                controlLookup: form => FindRecursive(form, controlName, policy));
        }

        public static TControl? FindByName<TControl>(string controlName, RecursionPolicy? policy = null)
            where TControl : Control
        {
            return FindAcrossForms(
                formMatcher: _ => true,
                controlLookup: form => FindRecursive(form, controlName, policy) as TControl) as TControl;
        }

        public static Control? FindInForm(string formName, string controlName, RecursionPolicy? policy = null)
        {
            if (string.IsNullOrEmpty(formName) || string.IsNullOrEmpty(controlName)) return null;
            policy ??= RecursionPolicy.Default;

            return FindAcrossForms(
                formMatcher: form => MatchesFormName(form, formName),
                controlLookup: form => FindRecursive(form, controlName, policy));
        }

        #endregion


        public static Form? FindForm(Control? control)
        {
            return control?.FindForm();
        }
    }
}
