#if UNITY_EDITOR
using System;
using System.Collections;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using System.Collections.Generic;

[CustomEditor(typeof(VirtualScrollRect))]
// [CustomEditor(typeof(VirtualScrollRect<>))]
public class VirtualScrollRectEditor : UnityEditor.UI.ScrollRectEditor
{
        public static class Event
        {
            public struct EventCallInfo
            {
                public object Target;
                public MethodInfo Method;
            }
            private static FieldInfo _m_CallsField;
            private static FieldInfo _m_DelegatesField;
            /// <summary>
            /// 获得 UnityEvent 的所有订阅者
            /// </summary>
            /// <param name="unityEvent"></param>
            /// <returns></returns>
            public static List<EventCallInfo> GetAllEventCalls(UnityEventBase unityEvent)
            {
                List<EventCallInfo> eventCalls = new List<EventCallInfo>();
                if (unityEvent == null) return eventCalls;

                // ======================
                // 1. 获取 Inspector 持久化订阅者
                // ======================
                int persistentCount = unityEvent.GetPersistentEventCount();
                for (int i = 0; i < persistentCount; i++)
                {
                    UnityEngine.Object target = unityEvent.GetPersistentTarget(i);
                    string methodName = unityEvent.GetPersistentMethodName(i);

                    if (target != null && !string.IsNullOrEmpty(methodName))
                    {
                        MethodInfo method = target.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static);
                        if (method != null)
                        {
                            eventCalls.Add(new EventCallInfo
                            {
                                Target = target,
                                Method = method
                            });
                        }
                    }
                }

                // ======================
                // 2. 获取 运行时 AddListener 订阅者（反射）
                // ======================
                try
                {
                    // 初始化反射字段（缓存一次）
                    if (_m_CallsField == null)
                    {
                        // 尝试多个可能的字段名，兼容不同 Unity 版本
                        string[] possibleCallsFieldNames = { "m_Calls", "calls" };
                        foreach (var fieldName in possibleCallsFieldNames)
                        {
                            _m_CallsField = typeof(UnityEventBase).GetField(fieldName, 
                                BindingFlags.NonPublic | BindingFlags.Instance);
                            if (_m_CallsField != null)
                                break;
                        }
                    }

                    object callsInstance = null;
                    if (_m_CallsField != null)
                    {
                        callsInstance = _m_CallsField.GetValue(unityEvent);
                    }

                    if (callsInstance == null) return eventCalls;

                    if (_m_DelegatesField == null)
                    {
                        // 尝试多个可能的字段名，兼容不同 Unity 版本
                        string[] possibleDelegatesFieldNames = { "m_RuntimeCalls", "m_Delegates", "delegates" };
                        foreach (var fieldName in possibleDelegatesFieldNames)
                        {
                            _m_DelegatesField = callsInstance.GetType().GetField(fieldName, 
                                BindingFlags.NonPublic | BindingFlags.Instance);
                            if (_m_DelegatesField != null)
                                break;
                        }
                    }

                    // 获取运行时委托数组
                    if (_m_DelegatesField != null)
                    {
                        var fieldValue = _m_DelegatesField.GetValue(callsInstance);
                        Delegate[] runtimeDelegates = null;
                        
                        // 尝试多种可能的字段类型
                        if (fieldValue is Delegate[] delegatesArray)
                        {
                            runtimeDelegates = delegatesArray;
                        }
                        else if (fieldValue is List<Delegate> delegatesList)
                        {
                            runtimeDelegates = delegatesList.ToArray();
                        }
                        else if (fieldValue is IList iList)
                        {
                            runtimeDelegates = new Delegate[iList.Count];
                            for (int i = 0; i < iList.Count; i++)
                            {
                                runtimeDelegates[i] = iList[i] as Delegate;
                            }
                        }

                        if (runtimeDelegates != null)
                        {
                            foreach (Delegate del in runtimeDelegates)
                            {
                                if (del == null) continue;

                                eventCalls.Add(new EventCallInfo
                                {
                                    Target = del.Target, // 订阅者对象
                                    Method = del.Method // 方法
                                });
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.Log($"Failed to get UnityEvent subscribers: {ex}");
                }

                return eventCalls;
            }
        }
    private SerializedProperty m_Template;
    private SerializedProperty m_ItemSize;
    private SerializedProperty m_Spacing;
    private SerializedProperty m_Padding;
    private SerializedProperty m_LayoutStyle;
    private SerializedProperty m_EnableVirtual;
    private SerializedProperty m_RenderType;
    private SerializedProperty m_CellAlignment;
    private SerializedProperty m_UseCustomPool;
    private SerializedProperty m_UseTemplateSize;
    private SerializedProperty m_Ouroboros;
    private int m_Index = 0;

    protected override void OnEnable()
    {
        base.OnEnable();
        m_Template = serializedObject.FindProperty("Template");
        m_ItemSize = serializedObject.FindProperty("CellSize");
        m_Spacing = serializedObject.FindProperty("Spacing");
        m_Padding = serializedObject.FindProperty("Padding");
        m_LayoutStyle = serializedObject.FindProperty("LayoutStyle");
        m_EnableVirtual = serializedObject.FindProperty("EnableVirtual");
        m_RenderType = serializedObject.FindProperty("m_RenderType");
        m_CellAlignment = serializedObject.FindProperty("m_CellAlignment");
        m_UseCustomPool = serializedObject.FindProperty("m_UseCustomPool");
        m_UseTemplateSize = serializedObject.FindProperty("m_UseTemplateSize");
        m_Ouroboros = serializedObject.FindProperty("m_Ouroboros");
    }

    public override void OnInspectorGUI()
    {
        base.OnInspectorGUI();
        serializedObject.Update();
        EditorGUILayout.PropertyField(m_EnableVirtual);
        EditorGUILayout.PropertyField(m_UseCustomPool);
        EditorGUILayout.PropertyField(m_UseTemplateSize);

        EditorGUILayout.Space(5);
        if (m_EnableVirtual.boolValue)
        {
            if (!m_UseCustomPool.boolValue)
            {
                EditorGUILayout.PropertyField(m_Template);
            }
            EditorGUILayout.PropertyField(m_RenderType);
            if (m_Template.objectReferenceValue == null && !m_UseCustomPool.boolValue)
            {
                EditorGUILayout.HelpBox("请先设置模板", MessageType.Warning);
            }
            EditorGUILayout.PropertyField(m_LayoutStyle);
            EditorGUILayout.Space(5);
            EditorGUILayout.PropertyField(m_Padding);
            EditorGUILayout.PropertyField(m_CellAlignment);
            EditorGUI.BeginDisabledGroup(m_UseTemplateSize.boolValue);
            {
                GameObject go = m_Template.objectReferenceValue as GameObject;
                if (go != null && m_UseTemplateSize.boolValue)
                {
                    RectTransform rectTransform = go.GetComponent<RectTransform>();
                    if (rectTransform != null)
                    {
                        m_ItemSize.vector2Value = rectTransform.rect.size;
                    }
                }
                EditorGUILayout.PropertyField(m_ItemSize);
            }
            EditorGUI.EndDisabledGroup();
            EditorGUILayout.PropertyField(m_Spacing);
            if (m_LayoutStyle.enumValueIndex == (int)LayoutType.Vertical || m_LayoutStyle.enumValueIndex == (int)LayoutType.Horizontal)
            {
                EditorGUILayout.PropertyField(m_Ouroboros);
            }
            EditorGUILayout.Space(5);

            if (EditorApplication.isPlaying)
            {
                EditorGUILayout.BeginVertical("Box");
                var scrollRect = (ScrollRect)serializedObject.targetObject;
                EditorGUILayout.LabelField("ContentSize", scrollRect.content?.sizeDelta.ToString() ?? "N/A");
                EditorGUILayout.LabelField("ItemCount", serializedObject.FindProperty("itemCount")?.intValue.ToString() ?? "N/A");
                EditorGUILayout.LabelField("VisibleItemCount", GetVisibleItemCount());
                EditorGUILayout.LabelField("EventListener", GetEventListenerNames());

                IScrollPool pool = null;
                var poolProp = serializedObject.targetObject.GetType().GetProperty("Pool", BindingFlags.Instance | BindingFlags.Public);
                if (poolProp != null)
                    pool = poolProp.GetValue(serializedObject.targetObject) as IScrollPool;

                if (m_UseCustomPool.boolValue)
                {
                    string poolName = pool != null ? pool.GetType().FullName : "自定义对象池为空";
                    EditorGUILayout.LabelField("Pool", poolName);
                }
                EditorGUILayout.Space(5);
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("ScrollToTop"))
                {
                    CallMethod("ScrollToTop");
                }
                if (GUILayout.Button("ScrollToBottom"))
                {
                    CallMethod("ScrollToBottom");
                }
                EditorGUILayout.EndHorizontal();

                var itemCountProp = serializedObject.FindProperty("itemCount");
                int maxIndex = itemCountProp != null ? itemCountProp.intValue - 1 : 0;
                m_Index = EditorGUILayout.IntSlider("Index", m_Index, 0, Mathf.Max(0, maxIndex));
                if (GUILayout.Button("ScrollToIndex"))
                {
                    CallMethod("ScrollToIndex", new object[] { m_Index });
                }
                EditorGUILayout.EndVertical();
            }
            else
            {
                EditorGUILayout.HelpBox("运行时查看更多信息", MessageType.Info);
            }
        }
        serializedObject.ApplyModifiedProperties();
    }

    private string GetVisibleItemCount()
    {
        var target = serializedObject.targetObject;
        var method = target.GetType().GetMethod("GetVisibleItems", BindingFlags.Instance | BindingFlags.Public);
        if (method != null)
        {
            var result = method.Invoke(target, null);
            if (result is IList list)
                return list.Count.ToString();
        }
        return "N/A";
    }

    private void CallMethod(string methodName, object[] args = null)
    {
        var method = serializedObject.targetObject.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public);
        method?.Invoke(serializedObject.targetObject, args);
    }

    private string GetEventListenerNames()
    {
        var target = serializedObject.targetObject;
        if (target == null) return string.Empty;

        string result = string.Empty;
        int totalCount = 0;
        var targetType = target.GetType();

        // onItemRenderedOfInterface (non-generic only)
        var field = targetType.GetField("onItemRenderedOfInterface", BindingFlags.Instance | BindingFlags.Public);
        if (field != null)
        {
            var val = field.GetValue(target) as UnityEventBase;
            if (val != null)
            {
                var calls = Utility.Event.GetAllEventCalls(val);
                for (int i = 0; i < calls.Count; i++)
                {
                    totalCount++;
                    result += $"[{i}] {calls[i].Method.Name}({calls[i].Target}),";
                }
            }
        }

        // onItemRendered
        var onItemRenderedField = targetType.GetField("onItemRendered", BindingFlags.Instance | BindingFlags.Public);
        if (onItemRenderedField != null)
        {
            var val = onItemRenderedField.GetValue(target) as UnityEventBase;
            if (val != null)
            {
                var calls = Event.GetAllEventCalls(val);
                for (int i = 0; i < calls.Count; i++)
                {
                    totalCount++;
                    result += $"[{i}] {calls[i].Method.Name}({calls[i].Target}),";
                }
            }
        }

        // OnItemRendered (UnityAction)
        var onItemRenderedActionField = targetType.GetField("OnItemRendered", BindingFlags.Instance | BindingFlags.Public);
        if (onItemRenderedActionField != null)
        {
            var del = onItemRenderedActionField.GetValue(target) as Delegate;
            if (del != null)
            {
                var invList = del.GetInvocationList();
                for (int i = 0; i < invList.Length; i++)
                {
                    totalCount++;
                    result += $"[{i}] {invList[i].Method.Name}({invList[i].Target}),";
                }
            }
        }

        // OnItemRenderedOfInterface (non-generic only)
        var onItemRenderedOfInterfaceField = targetType.GetField("OnItemRenderedOfInterface", BindingFlags.Instance | BindingFlags.Public);
        if (onItemRenderedOfInterfaceField != null)
        {
            var del = onItemRenderedOfInterfaceField.GetValue(target) as Delegate;
            if (del != null)
            {
                var invList = del.GetInvocationList();
                for (int i = 0; i < invList.Length; i++)
                {
                    totalCount++;
                    result += $"[{i}] {invList[i].Method.Name}({invList[i].Target}),";
                }
            }
        }

        return $"总计：{totalCount}个监听器{result}";
    }

    [MenuItem("GameObject/UI/VirtualScrollRect", false, 100)]
    public static void CreateVirtualScrollRect()
    {
        GameObject scrollView = new GameObject("VirtualScrollRect");
        if (Selection.activeGameObject != null)
        {
            scrollView.transform.SetParent(Selection.activeGameObject.transform);
            scrollView.transform.localPosition = Vector3.zero;
        }
        scrollView.AddComponent<CanvasRenderer>();
        scrollView.AddComponent<Image>().color = new Color(0.5f, 0.5f, 0.5f, 0.5f);
        var view = scrollView.AddComponent<VirtualScrollRect>();
        var rect1 = scrollView.GetComponent<RectTransform>();
        rect1.sizeDelta = new Vector2(400, 600);
        rect1.anchorMin = Vector2.one * 0.5f;
        rect1.anchorMax = Vector2.one * 0.5f;
        rect1.pivot = Vector2.one * 0.5f;
        scrollView.transform.localScale = Vector2.one;

        GameObject viewport = new GameObject("Viewport");
        viewport.transform.SetParent(scrollView.transform);
        viewport.AddComponent<CanvasRenderer>();
        viewport.AddComponent<RectMask2D>();
        var rect2 = viewport.GetComponent<RectTransform>();
        rect2.anchorMin = Vector2.zero;
        rect2.anchorMax = Vector2.one;
        rect2.pivot = Vector2.one * 0.5f;
        viewport.transform.localScale = Vector2.one;
        rect2.sizeDelta = Vector2.zero;
        view.viewport = rect2;

        GameObject content = new GameObject("Content");
        content.transform.SetParent(viewport.transform);
        content.transform.localScale = Vector2.one;
        var contentRect = content.AddComponent<RectTransform>();
        view.content = contentRect;
        contentRect.anchorMin = Vector2.up;
        contentRect.anchorMax = Vector2.one;
        contentRect.pivot = Vector2.up;
        contentRect.sizeDelta = new Vector2(0, (scrollView.transform as RectTransform).sizeDelta.y);

        #region 垂直滚动条
        GameObject barV = new GameObject("ScrollbarVertical");
        barV.transform.SetParent(scrollView.transform);
        barV.AddComponent<CanvasRenderer>();
        barV.AddComponent<Image>().color = new Color(0.8f, 0.8f, 0.8f, 1f);
        var scbv = barV.AddComponent<Scrollbar>();
        scbv.direction = Scrollbar.Direction.BottomToTop;
        scbv.value = 1;
        barV.transform.localScale = Vector2.one;
        var rect3 = barV.GetComponent<RectTransform>();
        rect3.anchorMin = Vector2.right;
        rect3.anchorMax = Vector2.one;
        rect3.pivot = Vector2.one;
        rect3.sizeDelta = new Vector2(20, 0);
        GameObject barVsliderArea = new GameObject("SlidingArea");
        barVsliderArea.transform.SetParent(barV.transform);
        var rect4 = barVsliderArea.AddComponent<RectTransform>();
        rect4.sizeDelta = Vector2.zero;
        rect4.anchoredPosition = Vector2.zero;
        rect4.anchorMin = Vector2.zero;
        rect4.anchorMax = Vector2.one;
        rect4.pivot = Vector2.one * 0.5f;
        barVsliderArea.transform.localScale = Vector2.one;

        GameObject barVHandler = new GameObject("Handle");
        barVHandler.transform.SetParent(barVsliderArea.transform);
        var rect5 = barVHandler.AddComponent<RectTransform>();
        rect5.sizeDelta = Vector2.zero;
        rect5.anchoredPosition = Vector2.zero;
        rect5.anchorMin = Vector2.zero;
        rect5.anchorMax = Vector2.one;
        rect5.pivot = Vector2.one * 0.5f;
        barVHandler.AddComponent<CanvasRenderer>();
        barVHandler.AddComponent<Image>();
        barVHandler.transform.localScale = Vector2.one;
        scbv.handleRect = rect5;

        view.verticalScrollbar = scbv;
        #endregion

        #region 水平滚动条
        GameObject barH = new GameObject("ScrollbarHorizontal");
        barH.transform.SetParent(scrollView.transform);
        barH.AddComponent<CanvasRenderer>();
        barH.AddComponent<Image>().color = new Color(0.8f, 0.8f, 0.8f, 1f);
        var sch = barH.AddComponent<Scrollbar>();
        sch.direction = Scrollbar.Direction.LeftToRight;
        sch.value = 0;
        barH.transform.localScale = Vector2.one;
        var rect6 = barH.GetComponent<RectTransform>();
        rect6.anchorMin = Vector2.zero;
        rect6.anchorMax = Vector2.right;
        rect6.pivot = Vector2.one * 0.5f;
        rect6.sizeDelta = new Vector2(0, 20);
        GameObject barHsliderArea = new GameObject("SlidingArea");
        barHsliderArea.transform.SetParent(barH.transform);
        var rect7 = barHsliderArea.AddComponent<RectTransform>();
        rect7.sizeDelta = Vector2.zero;
        rect7.anchoredPosition = Vector2.zero;
        rect7.anchorMin = Vector2.zero;
        rect7.anchorMax = Vector2.one;
        rect7.pivot = Vector2.one * 0.5f;
        barHsliderArea.transform.localScale = Vector2.one;

        GameObject barHHandler = new GameObject("Handle");
        barHHandler.transform.SetParent(barHsliderArea.transform);
        var rect8 = barHHandler.AddComponent<RectTransform>();
        rect8.sizeDelta = Vector2.zero;
        rect8.anchoredPosition = Vector2.zero;
        rect8.anchorMin = Vector2.zero;
        rect8.anchorMax = Vector2.one;
        rect8.pivot = Vector2.one * 0.5f;
        barHHandler.AddComponent<CanvasRenderer>();
        barHHandler.AddComponent<Image>();
        barHHandler.transform.localScale = Vector2.one;
        sch.handleRect = rect8;

        view.horizontalScrollbar = sch;
        #endregion
    }
}
#endif
