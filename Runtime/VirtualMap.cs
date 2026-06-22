using System;
using System.Collections;
using System.Collections.Generic;
#if UNITY_EDITOR
using UnityEditor;
#endif
using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// 虚拟地图/轮播图 - 中心对称显示版
/// 核心：以当前索引为中心，两侧各显示指定数量元素，双向无缝轮播，无0号占位
/// </summary>
public sealed class VirtualMap : MonoBehaviour
{
    [System.Serializable]
    public class MapData
    {
        public Transform MapTransform;
        public int MapIndex; // 真实业务索引，无占位偏移
    }
    [System.Serializable]
    public class MapRenderer : UnityEvent<int, GameObject> { }

    public enum LayoutType { Horizontal, Vertical };

    [Header("显示设置")]
    [Tooltip("中心索引两侧各显示的元素数量（比如设1=当前+左1+右1，共3个可视）")]
    public int CenterExtraShowCount = 1;
    public LayoutType Layout;
    public Vector2 CenterOffset; // 中心元素的基准位置（比如(0,0)就是屏幕中心）
    public Vector2 Spacing; // 元素之间的间距
    public Vector2 Size; // 单个元素的尺寸
    public GameObject MapPrefab;

    [Header("轮播控制")]
    public int StartCenterIndex = 0; // 初始中心索引
    public int CurrentCenterIndex; // 当前中心索引
    private int mapCount = 0; // 总元素数量
    public bool Loop = true; // 是否无限循环

    [Header("动画设置")]
    public float AnimationDuration = 0.35f;
    public AnimationCurve AnimationCurve = AnimationCurve.EaseInOut(0, 0, 1, 1);
    private bool isAnimating = false;
    public bool UseWholeMovement = true; // true=整体移动容器，false=逐个移动元素

    // 总生成元素数 = 两侧显示数*2 + 1（中心） + 1（无缝过渡）
    private int TotalGenCount => 2 * CenterExtraShowCount + 2;
    private List<MapData> m_VirtualMapList = new List<MapData>();
    public List<MapData> VirtualMapList => m_VirtualMapList;
    private GameObject m_Content; // 元素容器
    public MapRenderer onMapRendered = new MapRenderer();
    public UnityAction<int, GameObject> OnMapRendered;
    public UnityEvent onMoveFinished = new UnityEvent();
    public UnityAction OnMoveFinished;
    public UnityEvent<Vector3> OnMoving = new UnityEvent<Vector3>();
    public UnityAction<Vector3> onMoving;
    #region 工具方法：位置/尺寸设置（适配RectTransform和普通Transform）
    private void SetLocalPosition(Transform transform, Vector3 position)
    {
        if (transform is RectTransform rectTrans)
            rectTrans.anchoredPosition3D = position;
        else
            transform.localPosition = position;
    }

    private void SetSize(Transform transform, Vector2 size)
    {
        if (transform is RectTransform rectTrans)
            rectTrans.sizeDelta = size;
        else
            transform.localScale = new Vector3(size.x, size.y, 1f);
    }
    #endregion

    void Update()
    {
#if UNITY_EDITOR
        // 测试：右键=下一个（右/下），左键=上一个（左/上）
        if (Input.GetKeyDown(KeyCode.RightArrow)) NextMap();
        if (Input.GetKeyDown(KeyCode.LeftArrow)) LastMap();
#endif
    }

    /// <summary>
    /// 总元素数量（外部赋值时自动初始化）
    /// </summary>
    public int MapCount
    {
        get => mapCount;
        set
        {
            mapCount = Mathf.Max(1, value); // 至少1个元素
            InitMapElements();
        }
    }

    /// <summary>
    /// 获取当前中心元素数据
    /// </summary>
    public MapData CurrentCenterData => m_VirtualMapList.Count > 0 ? m_VirtualMapList[CenterExtraShowCount] : null;

    /// <summary>
    /// 初始化：生成对称显示所需的所有元素
    /// </summary>
    private void InitMapElements()
    {
        // 校验预制体
        if (MapPrefab == null)
        {
            Debug.LogWarning("VirtualMap: 元素预制体不能为空！");
            return;
        }

        // 创建/获取Content容器
        if (m_Content == null)
        {
            m_Content = transform.Find("Content")?.gameObject;
            if (m_Content == null)
            {
                m_Content = new GameObject("Content");
                m_Content.transform.SetParent(transform);
            }
        }
        SetLocalPosition(m_Content.transform, Vector3.zero);

        // 清空旧元素
        foreach (var data in m_VirtualMapList)
        {
            if (data.MapTransform != null) DestroyImmediate(data.MapTransform.gameObject);
        }
        m_VirtualMapList.Clear();

        // 生成元素（总数量=2*两侧数+2）
        for (int i = 0; i < TotalGenCount; i++)
        {
            GameObject go = Instantiate(MapPrefab, m_Content.transform);
            go.name = $"Map_Temp_{i}";

            // 初始位置（先占位，RefreshMaps会重新计算对称位置）
            SetLocalPosition(go.transform, Vector3.zero);
            SetSize(go.transform, Size);

            // 添加到列表
            m_VirtualMapList.Add(new MapData
            {
                MapTransform = go.transform,
                MapIndex = 0
            });
        }

        // 初始化中心索引并刷新布局
        CurrentCenterIndex = Mathf.Clamp(StartCenterIndex, 0, mapCount - 1);
        RefreshSymmetricLayout();
    }

    /// <summary>
    /// 刷新对称布局：以当前中心索引为核心，计算所有元素的位置和索引
    /// </summary>
    private void RefreshSymmetricLayout()
    {
        if (m_VirtualMapList.Count == 0 || mapCount == 0) return;

        // 遍历所有元素，计算对称位置和真实索引
        for (int i = 0; i < m_VirtualMapList.Count; i++)
        {
            var data = m_VirtualMapList[i];
            if (data.MapTransform == null) continue;

            // 1. 计算当前元素相对于中心的偏移量（比如：中心是索引2，i=1则偏移-1，i=3则偏移+1）
            int offsetFromCenter = i - CenterExtraShowCount;
            // 2. 计算真实业务索引（循环取模，保证无缝）
            int realIndex = (CurrentCenterIndex + offsetFromCenter + mapCount) % mapCount;
            data.MapIndex = realIndex;

            // 3. 计算对称位置（中心在CenterOffset，向左右/上下偏移）
            Vector3 targetPos = Layout == LayoutType.Horizontal
                ? new Vector3(CenterOffset.x + offsetFromCenter * Spacing.x, CenterOffset.y, 0f)
                : new Vector3(CenterOffset.x, CenterOffset.y + offsetFromCenter * Spacing.y, 0f);

            // 4. 设置位置和激活状态
            SetLocalPosition(data.MapTransform, targetPos);
            data.MapTransform.gameObject.SetActive(true);
            data.MapTransform.gameObject.name = $"Map_Index_{realIndex}";

            // 触发刷新回调
            onMapRendered?.Invoke(realIndex, data.MapTransform.gameObject);
            OnMapRendered?.Invoke(realIndex, data.MapTransform.gameObject);
        }
    }

    /// <summary>
    /// 移动到下一个（右/下）
    /// </summary>
    public void NextMap()
    {
        if (isAnimating) return;
        // 非循环模式：到最后一个则停止
        if (!Loop && CurrentCenterIndex >= mapCount - 1) return;

        StartCoroutine(AnimateMove(1));
    }

    /// <summary>
    /// 移动到上一个（左/上）
    /// </summary>
    public void LastMap()
    {
        if (isAnimating) return;
        // 非循环模式：到第一个则停止
        if (!Loop && CurrentCenterIndex <= 0) return;

        StartCoroutine(AnimateMove(-1));
    }

    /// <summary>
    /// 平移动画核心逻辑（direction=1：下一个，-1：上一个）
    /// </summary>
    private IEnumerator AnimateMove(int direction)
    {
        isAnimating = true;
        int elementCount = m_VirtualMapList.Count;
        if (elementCount == 0) yield break;

        // 计算单步移动偏移（右/下为+，左/上为-）
        Vector3 stepDelta = Layout == LayoutType.Horizontal
            ? new Vector3(-direction * Spacing.x, 0f, 0f)
            : new Vector3(0f, -direction * Spacing.y, 0f);

        // ==================== 模式1：整体移动容器（推荐，更流畅） ====================
        if (UseWholeMovement)
        {
            Vector3 startPos = m_Content.transform.localPosition;
            Vector3 targetPos = startPos + stepDelta;

            // 循环模式：提前把过渡元素放到目标位置（无缝核心）
            if (Loop)
            {
                if (direction > 0)
                {
                    // 右/下移动：把第一个元素移到最后，更新索引
                    var firstData = m_VirtualMapList[0];
                    int newIndex = (CurrentCenterData.MapIndex + CenterExtraShowCount + 1) % mapCount;
                    firstData.MapIndex = newIndex;

                    // 计算最后位置
                    Vector3 lastPos = Layout == LayoutType.Horizontal
                        ? new Vector3(CenterOffset.x + (elementCount - 1 - CenterExtraShowCount) * Spacing.x, CenterOffset.y, 0f)
                        : new Vector3(CenterOffset.x, CenterOffset.y + (elementCount - 1 - CenterExtraShowCount) * Spacing.y, 0f);
                    SetLocalPosition(firstData.MapTransform, lastPos);

                    // 重排列表
                    m_VirtualMapList.RemoveAt(0);
                    m_VirtualMapList.Add(firstData);
                }
                else
                {
                    // 左/上移动：把最后一个元素移到最前，更新索引
                    var lastData = m_VirtualMapList[elementCount - 1];
                    int newIndex = (CurrentCenterData.MapIndex - CenterExtraShowCount - 1 + mapCount) % mapCount;
                    lastData.MapIndex = newIndex;

                    // 计算最前位置
                    Vector3 firstPos = Layout == LayoutType.Horizontal
                        ? new Vector3(CenterOffset.x - (CenterExtraShowCount + 1) * Spacing.x, CenterOffset.y, 0f)
                        : new Vector3(CenterOffset.x, CenterOffset.y - (CenterExtraShowCount + 1) * Spacing.y, 0f);
                    SetLocalPosition(lastData.MapTransform, firstPos);

                    // 重排列表
                    m_VirtualMapList.RemoveAt(elementCount - 1);
                    m_VirtualMapList.Insert(0, lastData);
                }
            }

            // 平滑动画
            float elapsed = 0f;
            while (elapsed < AnimationDuration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / AnimationDuration);
                float curveValue = AnimationCurve.Evaluate(t);
                m_Content.transform.localPosition = Vector3.LerpUnclamped(startPos, targetPos, curveValue);
                Vector3 pos = m_Content.transform.localPosition;
                Vector3 deltaPos = m_Content.transform.localPosition - pos;
                onMoving?.Invoke(deltaPos);
                OnMoving?.Invoke(deltaPos);
                // Debug.Log(this.transform.gameObject.name + deltaPos);
                yield return null;
            }

            // 复位容器位置
            m_Content.transform.localPosition = Vector3.zero;

            // 更新中心索引
            UpdateCenterIndex(direction);

            // 刷新对称布局（保证元素位置和索引正确）
            RefreshSymmetricLayout();
        }
        // ==================== 模式2：逐个移动元素 ====================
        else
        {
            // 记录每个元素的起始位置
            Vector3[] startPositions = new Vector3[elementCount];
            for (int i = 0; i < elementCount; i++)
            {
                startPositions[i] = m_VirtualMapList[i].MapTransform.localPosition;
            }

            // 循环模式：提前放置过渡元素
            if (Loop)
            {
                if (direction > 0)
                {
                    // 右/下：第一个元素移到最后位置
                    var firstData = m_VirtualMapList[0];
                    Vector3 lastPos = Layout == LayoutType.Horizontal
                        ? new Vector3(CenterOffset.x + (elementCount - 1 - CenterExtraShowCount) * Spacing.x, CenterOffset.y, 0f)
                        : new Vector3(CenterOffset.x, CenterOffset.y + (elementCount - 1 - CenterExtraShowCount) * Spacing.y, 0f);
                    SetLocalPosition(firstData.MapTransform, lastPos);
                }
                else
                {
                    // 左/上：最后一个元素移到最前位置
                    var lastData = m_VirtualMapList[elementCount - 1];
                    Vector3 firstPos = Layout == LayoutType.Horizontal
                        ? new Vector3(CenterOffset.x - (CenterExtraShowCount + 1) * Spacing.x, CenterOffset.y, 0f)
                        : new Vector3(CenterOffset.x, CenterOffset.y - (CenterExtraShowCount + 1) * Spacing.y, 0f);
                    SetLocalPosition(lastData.MapTransform, firstPos);
                }
            }

            // 平滑动画
            float elapsed = 0f;
            while (elapsed < AnimationDuration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / AnimationDuration);
                float curveValue = AnimationCurve.Evaluate(t);

                // 计算整体移动的变化量
                Vector3 deltaPos = stepDelta * curveValue;

                // 逐个元素插值移动
                for (int i = 0; i < elementCount; i++)
                {
                    var data = m_VirtualMapList[i];
                    Vector3 targetPos = startPositions[i] + stepDelta;
                    SetLocalPosition(data.MapTransform, Vector3.LerpUnclamped(startPositions[i], targetPos, curveValue));
                }

                // 只触发一次事件，传递整体变化量
                onMoving?.Invoke(deltaPos);
                OnMoving?.Invoke(deltaPos);
                // Debug.Log(this.transform.gameObject.name + deltaPos);
                yield return null;
            }

            // 重排列表（循环模式）
            if (Loop)
            {
                if (direction > 0)
                {
                    var firstData = m_VirtualMapList[0];
                    m_VirtualMapList.RemoveAt(0);
                    m_VirtualMapList.Add(firstData);
                }
                else
                {
                    var lastData = m_VirtualMapList[elementCount - 1];
                    m_VirtualMapList.RemoveAt(elementCount - 1);
                    m_VirtualMapList.Insert(0, lastData);
                }
            }

            // 更新中心索引并刷新布局
            UpdateCenterIndex(direction);
            RefreshSymmetricLayout();
        }

        isAnimating = false;
        onMoveFinished?.Invoke();
        OnMoveFinished?.Invoke();
    }

    /// <summary>
    /// 更新中心索引（处理循环/非循环逻辑）
    /// </summary>
    private void UpdateCenterIndex(int direction)
    {
        if (Loop)
        {
            // 循环模式：取模保证索引在0~mapCount-1之间
            CurrentCenterIndex = (CurrentCenterIndex + direction + mapCount) % mapCount;
        }
        else
        {
            // 非循环模式：限制在0~mapCount-1之间
            CurrentCenterIndex = Mathf.Clamp(CurrentCenterIndex + direction, 0, mapCount - 1);
        }
    }

    /// <summary>
    /// 手动刷新布局（外部调用）
    /// </summary>
    public void RefreshMaps()
    {
        RefreshSymmetricLayout();
    }

    public void MoveToIndex(int index)
    {
        if (isAnimating)
        {
            return;
        }

        if (index < 0 || index >= mapCount)
        {
            Debug.LogWarning("Invalid index: " + index);
            return;
        }

        if (index == CurrentCenterIndex)
        {
            return;
        }

        StartCoroutine(AnimateMoveToIndex(index));
    }

    /// <summary>
    /// 平滑移动到指定索引
    /// </summary>
    /// <param name="targetIndex">目标索引</param>
    /// <returns></returns>
    private IEnumerator AnimateMoveToIndex(int targetIndex)
    {
        isAnimating = true;
        int elementCount = m_VirtualMapList.Count;
        if (elementCount == 0) yield break;

        // 计算移动方向和步数
        int currentIndex = CurrentCenterIndex;
        int direction = targetIndex > currentIndex ? 1 : -1;
        int steps = Mathf.Abs(targetIndex - currentIndex);

        // 循环模式下，计算最短路径
        if (Loop)
        {
            int reverseSteps = mapCount - steps;
            if (reverseSteps < steps)
            {
                direction = -direction;
                steps = reverseSteps;
            }
        }

        // 执行移动动画
        for (int i = 0; i < steps; i++)
        {
            yield return AnimateMove(direction);
        }

        isAnimating = false;
        onMoveFinished?.Invoke();
        OnMoveFinished?.Invoke();
    }
}

#region 泛型
public sealed class VirtualMap<T> : MonoBehaviour
{
    [System.Serializable]
    public class MapData
    {
        public Transform MapTransform;
        public int MapIndex; // 真实业务索引，无占位偏移
        /// <summary>
        /// 想要存入的数据
        /// </summary>
        public T UserData;
    }
    [System.Serializable]
    public class MapRenderer : UnityEvent<int, GameObject, T> { }

    public enum LayoutType { Horizontal, Vertical };

    [Header("显示设置")]
    [Tooltip("中心索引两侧各显示的元素数量（比如设1=当前+左1+右1，共3个可视）")]
    public int CenterExtraShowCount = 1;
    public LayoutType Layout;
    public Vector2 CenterOffset; // 中心元素的基准位置（比如(0,0)就是屏幕中心）
    public Vector2 Spacing; // 元素之间的间距
    public Vector2 Size; // 单个元素的尺寸
    public GameObject MapPrefab;

    [Header("轮播控制")]
    public int StartCenterIndex = 0; // 初始中心索引
    public int CurrentCenterIndex; // 当前中心索引
    private int mapCount = 0; // 总元素数量
    public bool Loop = true; // 是否无限循环

    [Header("动画设置")]
    public float AnimationDuration = 0.35f;
    public AnimationCurve AnimationCurve = AnimationCurve.EaseInOut(0, 0, 1, 1);
    private bool isAnimating = false;
    public bool UseWholeMovement = true; // true=整体移动容器，false=逐个移动元素

    // 总生成元素数 = 两侧显示数*2 + 1（中心） + 1（无缝过渡）
    private int TotalGenCount => 2 * CenterExtraShowCount + 2;
    private List<MapData> m_VirtualMapList = new List<MapData>();
    public List<MapData> VirtualMapList => m_VirtualMapList;
    private GameObject m_Content; // 元素容器
    public MapRenderer onMapRendered = new MapRenderer();
    public UnityAction<int, GameObject, T> OnMapRendered;
    public UnityEvent onMoveFinished = new UnityEvent();
    public UnityAction OnMoveFinished;
    public UnityEvent<Vector3> OnMoving = new UnityEvent<Vector3>();
    public UnityAction<Vector3> onMoving;
    #region 工具方法
    private void SetLocalPosition(Transform transform, Vector3 position)
    {
        if (transform is RectTransform rectTrans)
            rectTrans.anchoredPosition3D = position;
        else
            transform.localPosition = position;
    }

    private void SetSize(Transform transform, Vector2 size)
    {
        if (transform is RectTransform rectTrans)
            rectTrans.sizeDelta = size;
        else
            transform.localScale = new Vector3(size.x, size.y, 1f);
    }
    #endregion

    void Update()
    {
#if UNITY_EDITOR
        // 测试：右键=下一个（右/下），左键=上一个（左/上）
        if (Input.GetKeyDown(KeyCode.RightArrow)) NextMap();
        if (Input.GetKeyDown(KeyCode.LeftArrow)) LastMap();
#endif
    }

    /// <summary>
    /// 总元素数量（外部赋值时自动初始化）
    /// </summary>
    public int MapCount
    {
        get => mapCount;
        set
        {
            mapCount = Mathf.Max(1, value); // 至少1个元素
            InitMapElements();
        }
    }

    /// <summary>
    /// 获取当前中心元素数据
    /// </summary>
    public MapData CurrentCenterData => m_VirtualMapList.Count > 0 ? m_VirtualMapList[CenterExtraShowCount] : null;

    /// <summary>
    /// 初始化：生成对称显示所需的所有元素
    /// </summary>
    private void InitMapElements()
    {
        // 校验预制体
        if (MapPrefab == null)
        {
            Debug.LogWarning("VirtualMap: 元素预制体不能为空！");
            return;
        }

        // 创建/获取Content容器
        if (m_Content == null)
        {
            m_Content = transform.Find("Content")?.gameObject;
            if (m_Content == null)
            {
                m_Content = new GameObject("Content");
                m_Content.transform.SetParent(transform);
            }
        }
        SetLocalPosition(m_Content.transform, Vector3.zero);

        // 清空旧元素
        foreach (var data in m_VirtualMapList)
        {
            if (data.MapTransform != null) DestroyImmediate(data.MapTransform.gameObject);
        }
        m_VirtualMapList.Clear();

        // 生成元素（总数量=2*两侧数+2）
        for (int i = 0; i < TotalGenCount; i++)
        {
            GameObject go = Instantiate(MapPrefab, m_Content.transform);
            go.name = $"Map_Temp_{i}";

            // 初始位置（先占位，RefreshMaps会重新计算对称位置）
            SetLocalPosition(go.transform, Vector3.zero);
            SetSize(go.transform, Size);

            // 添加到列表
            m_VirtualMapList.Add(new MapData
            {
                MapTransform = go.transform,
                MapIndex = 0
            });
        }

        // 初始化中心索引并刷新布局
        CurrentCenterIndex = Mathf.Clamp(StartCenterIndex, 0, mapCount - 1);
        RefreshSymmetricLayout();
    }

    /// <summary>
    /// 刷新对称布局：以当前中心索引为核心，计算所有元素的位置和索引
    /// </summary>
    private void RefreshSymmetricLayout()
    {
        if (m_VirtualMapList.Count == 0 || mapCount == 0) return;

        // 遍历所有元素，计算对称位置和真实索引
        for (int i = 0; i < m_VirtualMapList.Count; i++)
        {
            var data = m_VirtualMapList[i];
            if (data.MapTransform == null) continue;

            // 1. 计算当前元素相对于中心的偏移量（比如：中心是索引2，i=1则偏移-1，i=3则偏移+1）
            int offsetFromCenter = i - CenterExtraShowCount;
            // 2. 计算真实业务索引（循环取模，保证无缝）
            int realIndex = (CurrentCenterIndex + offsetFromCenter + mapCount) % mapCount;
            data.MapIndex = realIndex;

            // 3. 计算对称位置（中心在CenterOffset，向左右/上下偏移）
            Vector3 targetPos = Layout == LayoutType.Horizontal
                ? new Vector3(CenterOffset.x + offsetFromCenter * Spacing.x, CenterOffset.y, 0f)
                : new Vector3(CenterOffset.x, CenterOffset.y + offsetFromCenter * Spacing.y, 0f);

            // 4. 设置位置和激活状态
            SetLocalPosition(data.MapTransform, targetPos);
            data.MapTransform.gameObject.SetActive(true);
            data.MapTransform.gameObject.name = $"Map_Index_{realIndex}";

            // 触发刷新回调
            onMapRendered?.Invoke(realIndex, data.MapTransform.gameObject, data.UserData);
            OnMapRendered?.Invoke(realIndex, data.MapTransform.gameObject, data.UserData);
        }
    }

    /// <summary>
    /// 移动到下一个（右/下）
    /// </summary>
    public void NextMap()
    {
        if (isAnimating) return;
        // 非循环模式：到最后一个则停止
        if (!Loop && CurrentCenterIndex >= mapCount - 1) return;

        StartCoroutine(AnimateMove(1));
    }

    /// <summary>
    /// 移动到上一个（左/上）
    /// </summary>
    public void LastMap()
    {
        if (isAnimating) return;
        // 非循环模式：到第一个则停止
        if (!Loop && CurrentCenterIndex <= 0) return;

        StartCoroutine(AnimateMove(-1));
    }

    /// <summary>
    /// 平移动画核心逻辑（direction=1：下一个，-1：上一个）
    /// </summary>
    private IEnumerator AnimateMove(int direction)
    {
        isAnimating = true;
        int elementCount = m_VirtualMapList.Count;
        if (elementCount == 0) yield break;

        // 计算单步移动偏移（右/下为+，左/上为-）
        Vector3 stepDelta = Layout == LayoutType.Horizontal
            ? new Vector3(-direction * Spacing.x, 0f, 0f)
            : new Vector3(0f, -direction * Spacing.y, 0f);

        // ==================== 模式1：整体移动容器（推荐，更流畅） ====================
        if (UseWholeMovement)
        {
            Vector3 startPos = m_Content.transform.localPosition;
            Vector3 targetPos = startPos + stepDelta;

            // 循环模式：提前把过渡元素放到目标位置（无缝核心）
            if (Loop)
            {
                if (direction > 0)
                {
                    // 右/下移动：把第一个元素移到最后，更新索引
                    var firstData = m_VirtualMapList[0];
                    int newIndex = (CurrentCenterData.MapIndex + CenterExtraShowCount + 1) % mapCount;
                    firstData.MapIndex = newIndex;

                    // 计算最后位置
                    Vector3 lastPos = Layout == LayoutType.Horizontal
                        ? new Vector3(CenterOffset.x + (elementCount - 1 - CenterExtraShowCount) * Spacing.x, CenterOffset.y, 0f)
                        : new Vector3(CenterOffset.x, CenterOffset.y + (elementCount - 1 - CenterExtraShowCount) * Spacing.y, 0f);
                    SetLocalPosition(firstData.MapTransform, lastPos);

                    // 重排列表
                    m_VirtualMapList.RemoveAt(0);
                    m_VirtualMapList.Add(firstData);
                }
                else
                {
                    // 左/上移动：把最后一个元素移到最前，更新索引
                    var lastData = m_VirtualMapList[elementCount - 1];
                    int newIndex = (CurrentCenterData.MapIndex - CenterExtraShowCount - 1 + mapCount) % mapCount;
                    lastData.MapIndex = newIndex;

                    // 计算最前位置
                    Vector3 firstPos = Layout == LayoutType.Horizontal
                        ? new Vector3(CenterOffset.x - (CenterExtraShowCount + 1) * Spacing.x, CenterOffset.y, 0f)
                        : new Vector3(CenterOffset.x, CenterOffset.y - (CenterExtraShowCount + 1) * Spacing.y, 0f);
                    SetLocalPosition(lastData.MapTransform, firstPos);

                    // 重排列表
                    m_VirtualMapList.RemoveAt(elementCount - 1);
                    m_VirtualMapList.Insert(0, lastData);
                }
            }

            // 平滑动画
            float elapsed = 0f;
            while (elapsed < AnimationDuration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / AnimationDuration);
                float curveValue = AnimationCurve.Evaluate(t);
                m_Content.transform.localPosition = Vector3.LerpUnclamped(startPos, targetPos, curveValue);
                Vector3 deltaPos = m_Content.transform.localPosition - startPos;
                onMoving?.Invoke(deltaPos);
                OnMoving?.Invoke(deltaPos);
                yield return null;
            }

            // 复位容器位置
            m_Content.transform.localPosition = Vector3.zero;

            // 更新中心索引
            UpdateCenterIndex(direction);

            // 刷新对称布局（保证元素位置和索引正确）
            RefreshSymmetricLayout();
        }
        // ==================== 模式2：逐个移动元素 ====================
        else
        {
            // 记录每个元素的起始位置
            Vector3[] startPositions = new Vector3[elementCount];
            for (int i = 0; i < elementCount; i++)
            {
                startPositions[i] = m_VirtualMapList[i].MapTransform.localPosition;
            }

            // 循环模式：提前放置过渡元素
            if (Loop)
            {
                if (direction > 0)
                {
                    // 右/下：第一个元素移到最后位置
                    var firstData = m_VirtualMapList[0];
                    Vector3 lastPos = Layout == LayoutType.Horizontal
                        ? new Vector3(CenterOffset.x + (elementCount - 1 - CenterExtraShowCount) * Spacing.x, CenterOffset.y, 0f)
                        : new Vector3(CenterOffset.x, CenterOffset.y + (elementCount - 1 - CenterExtraShowCount) * Spacing.y, 0f);
                    SetLocalPosition(firstData.MapTransform, lastPos);
                }
                else
                {
                    // 左/上：最后一个元素移到最前位置
                    var lastData = m_VirtualMapList[elementCount - 1];
                    Vector3 firstPos = Layout == LayoutType.Horizontal
                        ? new Vector3(CenterOffset.x - (CenterExtraShowCount + 1) * Spacing.x, CenterOffset.y, 0f)
                        : new Vector3(CenterOffset.x, CenterOffset.y - (CenterExtraShowCount + 1) * Spacing.y, 0f);
                    SetLocalPosition(lastData.MapTransform, firstPos);
                }
            }

            // 平滑动画
            float elapsed = 0f;
            while (elapsed < AnimationDuration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / AnimationDuration);
                float curveValue = AnimationCurve.Evaluate(t);

                // 计算整体移动的变化量
                Vector3 deltaPos = stepDelta * curveValue;

                // 逐个元素插值移动
                for (int i = 0; i < elementCount; i++)
                {
                    var data = m_VirtualMapList[i];
                    Vector3 targetPos = startPositions[i] + stepDelta;
                    SetLocalPosition(data.MapTransform, Vector3.LerpUnclamped(startPositions[i], targetPos, curveValue));
                }

                // 只触发一次事件，传递整体变化量
                onMoving?.Invoke(deltaPos);
                OnMoving?.Invoke(deltaPos);
                yield return null;
            }

            // 重排列表（循环模式）
            if (Loop)
            {
                if (direction > 0)
                {
                    var firstData = m_VirtualMapList[0];
                    m_VirtualMapList.RemoveAt(0);
                    m_VirtualMapList.Add(firstData);
                }
                else
                {
                    var lastData = m_VirtualMapList[elementCount - 1];
                    m_VirtualMapList.RemoveAt(elementCount - 1);
                    m_VirtualMapList.Insert(0, lastData);
                }
            }

            // 更新中心索引并刷新布局
            UpdateCenterIndex(direction);
            RefreshSymmetricLayout();
        }

        isAnimating = false;
        onMoveFinished?.Invoke();
        OnMoveFinished?.Invoke();
    }

    /// <summary>
    /// 更新中心索引（处理循环/非循环逻辑）
    /// </summary>
    private void UpdateCenterIndex(int direction)
    {
        if (Loop)
        {
            // 循环模式：取模保证索引在0~mapCount-1之间
            CurrentCenterIndex = (CurrentCenterIndex + direction + mapCount) % mapCount;
        }
        else
        {
            // 非循环模式：限制在0~mapCount-1之间
            CurrentCenterIndex = Mathf.Clamp(CurrentCenterIndex + direction, 0, mapCount - 1);
        }
    }

    /// <summary>
    /// 手动刷新布局（外部调用）
    /// </summary>
    public void RefreshMaps()
    {
        RefreshSymmetricLayout();
    }

    public void MoveToIndex(int index)
    {
        if (isAnimating)
        {
            return;
        }

        if (index < 0 || index >= mapCount)
        {
            Debug.LogWarning("Invalid index: " + index);
            return;
        }

        if (index == CurrentCenterIndex)
        {
            return;
        }

        StartCoroutine(AnimateMoveToIndex(index));
    }

    /// <summary>
    /// 平滑移动到指定索引
    /// </summary>
    /// <param name="targetIndex">目标索引</param>
    /// <returns></returns>
    private IEnumerator AnimateMoveToIndex(int targetIndex)
    {
        isAnimating = true;
        int elementCount = m_VirtualMapList.Count;
        if (elementCount == 0) yield break;

        // 计算移动方向和步数
        int currentIndex = CurrentCenterIndex;
        int direction = targetIndex > currentIndex ? 1 : -1;
        int steps = Mathf.Abs(targetIndex - currentIndex);

        // 循环模式下，计算最短路径
        if (Loop)
        {
            int reverseSteps = mapCount - steps;
            if (reverseSteps < steps)
            {
                direction = -direction;
                steps = reverseSteps;
            }
        }

        // 执行移动动画
        for (int i = 0; i < steps; i++)
        {
            yield return AnimateMove(direction);
        }

        isAnimating = false;
        onMoveFinished?.Invoke();
        OnMoveFinished?.Invoke();
    }
}
#endregion

#if UNITY_EDITOR
[CustomEditor(typeof(VirtualMap))]
public class VirtualMapEditor : Editor
{
    public override void OnInspectorGUI()
    {
        base.OnInspectorGUI();
        VirtualMap vm = (VirtualMap)target;

        // 手动刷新按钮
        if (GUILayout.Button("刷新对称布局"))
        {
            vm.RefreshMaps();
        }

    }

    /// <summary>
    /// 在编辑器中创建VirtualMap对象
    /// </summary>
    [MenuItem("GameObject/UI/VirtualMap(Rect or Transform)", false, 10)]
    public static void CreateVirtualMap()
    {
        GameObject parent = Selection.activeGameObject;
        GameObject vmObj = new GameObject("VirtualMap", typeof(RectTransform));
        VirtualMap vm = vmObj.AddComponent<VirtualMap>();

        // 创建Content容器
        GameObject content = new GameObject("Content", typeof(RectTransform));
        content.transform.SetParent(vmObj.transform);
        (content.transform as RectTransform).anchoredPosition = Vector2.zero;
        (content.transform as RectTransform).sizeDelta = Vector2.zero;

        // 挂到选中的父物体（优先UI父物体）
        if (parent != null && parent.GetComponent<RectTransform>() != null)
        {
            vmObj.transform.SetParent(parent.transform, false);
            (vmObj.transform as RectTransform).anchoredPosition = Vector2.zero;
            (vmObj.transform as RectTransform).sizeDelta = new Vector2(500, 300); // 默认尺寸
        }

        // 选中创建的对象
        Selection.activeGameObject = vmObj;
    }
}
#endif