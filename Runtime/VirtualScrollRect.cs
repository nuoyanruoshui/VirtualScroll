using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

public interface IScrollItem
{
    void SetData(params object[] args);
}

public interface IScrollPool
{
    GameObject GetItem();
    void ReturnItem(GameObject item);
}

public enum RenderType
{
    EveryMovement,
    AfterRowOrColumn
}

public enum LayoutType
{
    Vertical,
    Horizontal,
    GridVertical,
    GridHorizontal
}

[Serializable]
public class ItemData
{
    public RectTransform item;
    public int index;
    public Vector2Int CellPosition;
}

// ============================================================
// 抽象基类 — 虚拟滚动列表的核心逻辑
// 子类只需提供 ItemData 工厂方法和事件派发方式
// ============================================================
public abstract class VirtualScrollRectBase : ScrollRect
{
    [SerializeField, HideInInspector]
    private int itemCount = 0;

    public int ItemCount
    {
        get => itemCount;
        set
        {
            // 不做同值 early-return：数据可能已原地变化（如筛选后数量相同、价格/解锁状态刷新），
            // 每次赋值都强制全量刷新，保证显示与数据一致（setter 是唯一刷新入口，调用方无需再调 RefreshItems）
            itemCount = value;
            CalcugulateSize();
            RefreshItems();
        }
    }

    public GameObject Template;
    public Vector2 CellSize = Vector2.one * 100;
    public Vector2 Spacing;
    public RectOffset Padding;
    public LayoutType LayoutStyle = LayoutType.Vertical;

    protected List<ItemData> m_ItemList = new List<ItemData>();

    [Tooltip("是否启用虚拟列表")]
    public bool EnableVirtual = true;

    [SerializeField, Tooltip("是否使用模板自身尺寸")]
    private bool m_UseTemplateSize = true;

    [SerializeField, Tooltip("渲染刷新类型")]
    private RenderType m_RenderType = RenderType.AfterRowOrColumn;

    [SerializeField]
    private TextAnchor m_CellAlignment = TextAnchor.UpperLeft;

    private IScrollPool m_Pool;

    public IScrollPool Pool => m_Pool;

    [SerializeField, Tooltip("是否使用自定义对象池")]
    private bool m_UseCustomPool = false;

    [SerializeField, Tooltip("在Vertical或者Horizontal时可开启衔尾循环模式，\n开启后会在滚动到末尾时自动衔接到开头，反之亦然")]
    private bool m_Ouroboros = false;

    // ---- 工厂与事件（子类提供具体实现） ----
    protected abstract ItemData CreateItemData();
    protected abstract void RaiseItemRendered(int dataIndex, GameObject go, int listIndex);

    // ---- 滚动条状态恢复 ----
    private Scrollbar m_SavedVerticalScrollbar;
    private Scrollbar m_SavedHorizontalScrollbar;

    // ---- 缓存字段 ----
    private List<ItemData> m_CachedVisibleItems;
    private RectTransform m_LastTransformRect;
    private Vector2 m_LastTransformSize;
    private Vector3 m_LastTransformPosition;
    private float m_LastScrollPosition = -1f;
    private int m_LastStartIndex = 0;
    private int m_CachedColumns = -1;
    private int m_CachedRows = -1;
    private float m_CachedViewportWidth = -1f;
    private float m_CachedViewportHeight = -1f;
    private bool m_SizeDirty = false;

    // ---- 滚动事件合并：同帧多次事件只记录最新值，LateUpdate 每帧统一处理一次（不丢最终位置） ----
    private Vector2 m_PendingScrollValue;
    private bool m_ScrollDirty = false;

    // ---- 视口尺寸处理缓存：仅尺寸真正变化时重算池 ----
    private Vector2 m_LastViewportSize = new Vector2(-1f, -1f);

    // P2 无分配相交检测：复用 corner 数组，避免每次 GetBounds 分配 new Vector3[4]
    private readonly Vector3[] m_CornersA = new Vector3[4];
    private readonly Vector3[] m_CornersB = new Vector3[4];

    // ================================================================
    // 获取可见项（带缓存）
    // ================================================================
    public List<ItemData> GetVisibleItems()
    {
        var currentTransform = transform as RectTransform;
        var currentSize = currentTransform.rect.size;
        var currentPosition = currentTransform.position;

        if (m_CachedVisibleItems == null ||
            m_LastTransformRect != currentTransform ||
            m_LastTransformSize != currentSize ||
            m_LastTransformPosition != currentPosition)
        {
            if (m_CachedVisibleItems == null)
                m_CachedVisibleItems = new List<ItemData>(m_ItemList.Count);
            else
                m_CachedVisibleItems.Clear();

            for (int i = 0; i < m_ItemList.Count; i++)
            {
                var item = m_ItemList[i];
                if (item.item.gameObject.activeSelf && QuickIntersects(item.item, transform as RectTransform))
                    m_CachedVisibleItems.Add(item);
            }

            m_LastTransformRect = currentTransform;
            m_LastTransformSize = currentSize;
            m_LastTransformPosition = currentPosition;
        }

        return m_CachedVisibleItems;
    }

    // ================================================================
    // 无分配快速相交判断（替代 RectTransformExtension.Intersects，
    // 复用 corner 数组避免每次 GetBounds 分配 new Vector3[4]；与 GetBounds 的 2D AABB 语义一致）
    // ================================================================
    private bool QuickIntersects(RectTransform a, RectTransform b)
    {
        a.GetWorldCorners(m_CornersA);
        b.GetWorldCorners(m_CornersB);
        return m_CornersA[0].x <= m_CornersB[2].x && m_CornersA[2].x >= m_CornersB[0].x
            && m_CornersA[0].y <= m_CornersB[2].y && m_CornersA[2].y >= m_CornersB[0].y;
    }

    // ================================================================
    // 计算内容尺寸
    // ================================================================
    private void CalcugulateSize()
    {
        switch (LayoutStyle)
        {
            case LayoutType.Vertical: SetupVerticalLayout(); break;
            case LayoutType.Horizontal: SetupHorizontalLayout(); break;
            case LayoutType.GridVertical: SetupGridVerticalLayout(); break;
            case LayoutType.GridHorizontal: SetupGridHorizontalLayout(); break;
        }
    }

    // ================================================================
    // 生命周期
    // ================================================================
    protected override void OnEnable()
    {
        base.OnEnable();
        onValueChanged.RemoveListener(OnScrollChanged);
        onValueChanged.AddListener(OnScrollChanged);
        UpdateOuroborosScrollbar();
    }

    protected override void OnDisable()
    {
        base.OnDisable();
        onValueChanged.RemoveListener(OnScrollChanged);
        // 退出时恢复滚动条，并清除待处理标记（避免下次启用时处理过期事件）
        RestoreScrollbar();
        m_ScrollDirty = false;
        m_SizeDirty = false;
    }

    // ================================================================
    // 视口尺寸变化自动重算池容量
    // ================================================================
    protected override void OnRectTransformDimensionsChange()
    {
        base.OnRectTransformDimensionsChange();
        if (!Application.isPlaying || !EnableVirtual || m_ItemList.Count == 0) return;
        // 只在下一帧统一处理，避免在布局回调里做重布局
        m_SizeDirty = true;
    }

    protected override void LateUpdate()
    {
        base.LateUpdate();

        // 1. 滚动刷新：每帧最多一次，应用最新位置（不丢同帧内最后一次事件）
        if (m_ScrollDirty)
        {
            m_ScrollDirty = false;
            ProcessScroll(m_PendingScrollValue);
        }

        // 2. 视口尺寸重算：仅尺寸真正变化时才重建池，避免布局回调抖动
        if (!m_SizeDirty) return;
        m_SizeDirty = false;

        Vector2 currentViewportSize = (transform as RectTransform).rect.size;
        if (currentViewportSize == m_LastViewportSize) return;
        m_LastViewportSize = currentViewportSize;

        // 列/行缓存失效
        m_CachedColumns = -1;
        m_CachedRows = -1;
        m_CachedViewportWidth = -1f;
        m_CachedViewportHeight = -1f;

        CalcugulateSize();
        RefreshItems(true);
    }
#if UNITY_EDITOR
    protected override void OnValidate()
    {
        base.OnValidate();
        UpdateOuroborosScrollbar();
    }
#endif

    public void SetPool(IScrollPool pool)
    {
        m_Pool = pool;
        m_UseCustomPool = true;
    }

    private void UpdateOuroborosScrollbar()
    {
        if (!Application.isPlaying) return;
        if (m_Ouroboros)
        {
            m_SavedVerticalScrollbar = verticalScrollbar;
            m_SavedHorizontalScrollbar = horizontalScrollbar;
            if (verticalScrollbar != null) verticalScrollbar.gameObject.SetActive(false);
            if (horizontalScrollbar != null) horizontalScrollbar.gameObject.SetActive(false);
        }
        else
        {
            RestoreScrollbar();
        }
    }

    private void RestoreScrollbar()
    {
        if (m_SavedVerticalScrollbar != null)
        {
            m_SavedVerticalScrollbar.gameObject.SetActive(true);
            m_SavedVerticalScrollbar = null;
        }
        if (m_SavedHorizontalScrollbar != null)
        {
            m_SavedHorizontalScrollbar.gameObject.SetActive(true);
            m_SavedHorizontalScrollbar = null;
        }
    }

    // ================================================================
    // 滚动事件处理
    // ================================================================
    private void OnScrollChanged(Vector2 v)
    {
        if (!EnableVirtual) return;

        // 同帧内多次滚动事件合并：只记录最新位置，LateUpdate 里每帧统一处理一次。
        // 相比"跳过同帧后续事件"的方案，这里不会丢失最后一次位置更新（见 ProcessScroll）
        m_PendingScrollValue = v;
        m_ScrollDirty = true;
    }

    private void ProcessScroll(Vector2 v)
    {
        if (m_RenderType == RenderType.EveryMovement)
        {
            float scrollDelta = 0f;
            if (LayoutStyle == LayoutType.Vertical || LayoutStyle == LayoutType.GridVertical)
                scrollDelta = Mathf.Abs(v.y) - m_LastScrollPosition;
            else if (LayoutStyle == LayoutType.Horizontal || LayoutStyle == LayoutType.GridHorizontal)
                scrollDelta = Mathf.Abs(v.x) - m_LastScrollPosition;

            if (Mathf.Abs(scrollDelta) >= 0.005f)
            {
                RefreshItems(true);
                if (LayoutStyle == LayoutType.Vertical || LayoutStyle == LayoutType.GridVertical)
                    m_LastScrollPosition = Mathf.Abs(v.y);
                else if (LayoutStyle == LayoutType.Horizontal || LayoutStyle == LayoutType.GridHorizontal)
                    m_LastScrollPosition = Mathf.Abs(v.x);
            }
        }
        else if (m_RenderType == RenderType.AfterRowOrColumn)
        {
            int newStartIndex = CalculateStartIndex(v);
            if (HasIndexChangedByRowOrColumn(newStartIndex))
            {
                RefreshItems(true);
                m_LastStartIndex = newStartIndex;
            }
        }
    }

    private int CalculateStartIndex(Vector2 v)
    {
        switch (LayoutStyle)
        {
            case LayoutType.Vertical:
                {
                    float contentY = Mathf.Max(0f, content.anchoredPosition.y);
                    contentY -= Padding.top;
                    return Mathf.Max(0, (int)Mathf.Floor(contentY / (CellSize.y + Spacing.y)));
                }
            case LayoutType.Horizontal:
                {
                    float contentX = Mathf.Max(0f, -content.anchoredPosition.x);
                    contentX -= Padding.left;
                    return Mathf.Max(0, (int)Mathf.Floor(contentX / (CellSize.x + Spacing.x)));
                }
            case LayoutType.GridVertical:
                {
                    float contentY = Mathf.Max(0f, content.anchoredPosition.y);
                    contentY -= Padding.top;
                    int topRow = Mathf.Max(0, (int)Mathf.Floor(contentY / (CellSize.y + Spacing.y)));
                    return topRow * GetCachedColumns();
                }
            case LayoutType.GridHorizontal:
                {
                    float contentX = Mathf.Max(0f, -content.anchoredPosition.x);
                    contentX -= Padding.left;
                    int leftCol = Mathf.Max(0, (int)Mathf.Floor(contentX / (CellSize.x + Spacing.x)));
                    return leftCol * GetCachedRows();
                }
            default: return 0;
        }
    }

    private bool HasIndexChangedByRowOrColumn(int newStartIndex)
    {
        switch (LayoutStyle)
        {
            case LayoutType.Vertical:
            case LayoutType.Horizontal:
                return newStartIndex != m_LastStartIndex;
            case LayoutType.GridVertical:
                {
                    int columns = GetCachedColumns();
                    return newStartIndex / columns != m_LastStartIndex / columns;
                }
            case LayoutType.GridHorizontal:
                {
                    int rows = GetCachedRows();
                    return newStartIndex / rows != m_LastStartIndex / rows;
                }
            default:
                return newStartIndex != m_LastStartIndex;
        }
    }

    // ================================================================
    // 行列数缓存
    // ================================================================
    private int GetCachedColumns()
    {
        float currentWidth = (transform as RectTransform).rect.width;
        if (Math.Abs(m_CachedViewportWidth - currentWidth) > 0.1f || m_CachedColumns == -1)
        {
            m_CachedViewportWidth = currentWidth;
            float available = currentWidth - (Padding.left + Padding.right);
            m_CachedColumns = Mathf.Max(1, Mathf.FloorToInt((available + Spacing.x) / (CellSize.x + Spacing.x)));
        }
        return m_CachedColumns;
    }

    private int GetCachedRows()
    {
        float currentHeight = (transform as RectTransform).rect.height;
        if (Math.Abs(m_CachedViewportHeight - currentHeight) > 0.1f || m_CachedRows == -1)
        {
            m_CachedViewportHeight = currentHeight;
            float available = currentHeight - (Padding.top + Padding.bottom);
            m_CachedRows = Mathf.Max(1, Mathf.FloorToInt((available + Spacing.y) / (CellSize.y + Spacing.y)));
        }
        return m_CachedRows;
    }

    // ================================================================
    // 布局初始化
    // ================================================================
    private void SetupVerticalLayout()
    {
        float totalHeight = CellSize.y * itemCount + Spacing.y * Mathf.Max(0, itemCount - 1) + Padding.top + Padding.bottom;
        content.sizeDelta = new Vector2(0, totalHeight);
        content.anchorMin = Vector2.up;
        content.anchorMax = Vector2.one;
        content.pivot = Vector2.up;

        if (m_Ouroboros)
        {
            movementType = MovementType.Unrestricted;
            UpdateOuroborosScrollbar();
        }

        float height = ((RectTransform)transform).rect.height;
        height -= Padding.top + Padding.bottom;
        int least = Mathf.CeilToInt(height / (CellSize.y + Spacing.y)) + 2;
        AdjustItemCount(Mathf.Min(least, itemCount));
    }

    private void SetupHorizontalLayout()
    {
        float totalWidth = CellSize.x * itemCount + Spacing.x * Mathf.Max(0, itemCount - 1) + Padding.left + Padding.right;
        content.sizeDelta = new Vector2(totalWidth, 0);
        content.anchorMin = Vector2.zero;
        content.anchorMax = Vector2.up;
        content.pivot = Vector2.up;

        if (m_Ouroboros)
        {
            movementType = MovementType.Unrestricted;
            UpdateOuroborosScrollbar();
        }

        float width = ((RectTransform)transform).rect.width;
        width -= Padding.left + Padding.right;
        int least = Mathf.CeilToInt(width / (CellSize.x + Spacing.x)) + 2;
        AdjustItemCount(Mathf.Min(least, itemCount));
    }

    private void SetupGridVerticalLayout()
    {
        int columns = GetCachedColumns();
        int rows = Mathf.CeilToInt((float)itemCount / columns);
        float totalHeight = rows * CellSize.y + Mathf.Max(0, rows - 1) * Spacing.y + Padding.top + Padding.bottom;
        content.sizeDelta = new Vector2(0, totalHeight);
        content.anchorMin = Vector2.up;
        content.anchorMax = Vector2.one;
        content.pivot = Vector2.up;

        float height = ((RectTransform)transform).rect.height;
        height -= Padding.top + Padding.bottom;
        int leastRows = Mathf.CeilToInt(height / (CellSize.y + Spacing.y)) + 2;
        leastRows = Mathf.Min(leastRows, rows);
        AdjustItemCount(Mathf.Min(leastRows * columns, itemCount));
    }

    private void SetupGridHorizontalLayout()
    {
        int rows = GetCachedRows();
        int columns = Mathf.CeilToInt((float)itemCount / rows);
        content.sizeDelta = new Vector2(
            columns * CellSize.x + Mathf.Max(0, columns - 1) * Spacing.x + Padding.left + Padding.right,
            0);
        content.anchorMin = Vector2.zero;
        content.anchorMax = Vector2.up;
        content.pivot = Vector2.up;

        float width = ((RectTransform)transform).rect.width;
        width -= Padding.left + Padding.right;
        int leastCols = Mathf.CeilToInt(width / (CellSize.x + Spacing.x)) + 2;
        leastCols = Mathf.Min(leastCols, columns);
        AdjustItemCount(Mathf.Min(leastCols * rows, itemCount));
    }

    // ================================================================
    // 调整虚拟项数量
    // ================================================================
    private void AdjustItemCount(int targetCount)
    {
        int diff = targetCount - m_ItemList.Count;

        if (Template == null && !m_UseCustomPool)
        {
            Debug.LogWarning("ScrollView:预制体为空");
            return;
        }

        if (diff > 0)
        {
            for (int i = 0; i < diff; i++)
            {
                GameObject item;
                if (m_UseCustomPool)
                {
                    if (m_Pool == null)
                    {
                        item = GameObject.Instantiate(Template, content, false);
                        Debug.Log("使用自定义池，但池为空，默认创建对象");
                    }
                    else
                    {
                        item = m_Pool.GetItem();
                    }
                }
                else
                {
                    item = GameObject.Instantiate(Template, content, false);
                }

                ItemData itemInfo = CreateItemData();
                itemInfo.item = item.GetComponent<RectTransform>();
                itemInfo.index = m_ItemList.Count;
                m_ItemList.Add(itemInfo);
                item.SetActive(false);
                var rect = itemInfo.item;
                rect.sizeDelta = CellSize;
                rect.localScale = Vector3.zero;
                rect.anchoredPosition = Vector2.zero;
                SetChildAlignment(rect);
            }
        }
        else if (diff < 0)
        {
            for (int i = 0; i < -diff; i++)
            {
                if (m_ItemList.Count == 0) break;

                GameObject go = m_ItemList[m_ItemList.Count - 1].item.gameObject;
                m_ItemList.RemoveAt(m_ItemList.Count - 1);

                if (m_UseCustomPool)
                {
                    if (m_Pool != null) m_Pool.ReturnItem(go);
                    else Destroy(go);
                }
                else
                {
                    Destroy(go);
                }
            }
        }
    }

    private void SetChildAlignment(RectTransform rect)
    {
        Vector2 result = Vector2.zero;
        switch (m_CellAlignment)
        {
            case TextAnchor.UpperLeft: result = new Vector2(0, 1); break;
            case TextAnchor.UpperCenter: result = new Vector2(0.5f, 1); break;
            case TextAnchor.UpperRight: result = new Vector2(1, 1); break;
            case TextAnchor.MiddleLeft: result = new Vector2(0, 0.5f); break;
            case TextAnchor.MiddleCenter: result = new Vector2(0.5f, 0.5f); break;
            case TextAnchor.MiddleRight: result = new Vector2(1, 0.5f); break;
            case TextAnchor.LowerLeft: result = new Vector2(0, 0); break;
            case TextAnchor.LowerCenter: result = new Vector2(0.5f, 0); break;
            case TextAnchor.LowerRight: result = new Vector2(1, 0); break;
        }
        rect.pivot = result;
        rect.anchorMin = result;
        rect.anchorMax = result;
    }

    // ================================================================
    // 刷新项信息
    // ================================================================
    public void RefreshItems()
    {
        RefreshItems(false);
    }

    /// <summary>
    /// 刷新列表
    /// </summary>
    /// <param name="deltaOnly">true=只重渲染数据索引发生变化的项（滚动路径用）；
    /// false=全量重渲染（数据变更路径用，保持原语义）</param>
    public void RefreshItems(bool deltaOnly)
    {
        switch (LayoutStyle)
        {
            case LayoutType.Vertical: RefreshVItem(deltaOnly); break;
            case LayoutType.Horizontal: RefreshHItem(deltaOnly); break;
            case LayoutType.GridVertical: RefreshGridVertical(deltaOnly); break;
            case LayoutType.GridHorizontal: RefreshGridHorizontal(deltaOnly); break;
        }
    }

    private void RefreshVItem(bool deltaOnly)
    {
        float contentY = m_Ouroboros ? content.anchoredPosition.y : Mathf.Max(0f, content.anchoredPosition.y);
        contentY -= Padding.top;

        int index = (int)Mathf.Floor(contentY / (CellSize.y + Spacing.y));
        if (!m_Ouroboros) index = Mathf.Max(0, index);

        UpdateItemPositions(index, (pos, _) =>
        {
            float yPos = Padding.top + pos * CellSize.y + pos * Spacing.y;
            return new Vector2(0, -yPos);
        }, deltaOnly);
    }

    private void RefreshHItem(bool deltaOnly)
    {
        float contentX = m_Ouroboros ? -content.anchoredPosition.x : Mathf.Max(0f, -content.anchoredPosition.x);
        contentX -= Padding.left;

        int index = (int)Mathf.Floor(contentX / (CellSize.x + Spacing.x));
        if (!m_Ouroboros) index = Mathf.Max(0, index);

        UpdateItemPositions(index, (pos, _) =>
        {
            float xPos = Padding.left + pos * CellSize.x + pos * Spacing.x;
            return new Vector2(xPos, 0);
        }, deltaOnly);
    }

    private void RefreshGridVertical(bool deltaOnly)
    {
        int columns = GetCachedColumns();
        float contentY = Mathf.Max(0f, content.anchoredPosition.y);
        contentY -= Padding.top;
        int topRow = Mathf.Max(0, (int)Mathf.Floor(contentY / (CellSize.y + Spacing.y)));

        UpdateItemPositions(topRow * columns, (pos, _) =>
        {
            int col = pos % columns;
            int row = pos / columns;
            float xPos = Padding.left + col * (CellSize.x + Spacing.x);
            float yPos = Padding.top + row * (CellSize.y + Spacing.y);
            return new Vector2(xPos, -yPos);
        }, deltaOnly);
    }

    private void RefreshGridHorizontal(bool deltaOnly)
    {
        int rows = GetCachedRows();
        float contentX = Mathf.Max(0f, -content.anchoredPosition.x);
        contentX -= Padding.left;
        int leftCol = Mathf.Max(0, (int)Mathf.Floor(contentX / (CellSize.x + Spacing.x)));

        UpdateItemPositions(leftCol * rows, (pos, _) =>
        {
            int row = pos % rows;
            int col = pos / rows;
            float xPos = Padding.left + col * (CellSize.x + Spacing.x);
            float yPos = Padding.top + row * (CellSize.y + Spacing.y);
            return new Vector2(xPos, -yPos);
        }, deltaOnly);
    }

    // ================================================================
    // 通用项位置更新（核心方法）
    // ================================================================
    private void UpdateItemPositions(int startIndex, Func<int, int, Vector2> posCalc, bool deltaOnly)
    {
        if (m_ItemList.Count == 0) return;
        if (itemCount <= 0)
        {
            foreach (var item in m_ItemList) item.item.gameObject.SetActive(false);
            return;
        }

        startIndex = ClampStartIndex(startIndex);

        int headIdx = m_ItemList[0].index;

        // ---- 重排：将物理项滑动到正确的顺序 ----
        if (startIndex < headIdx)
        {
            int count = Mathf.Min(headIdx - startIndex, m_ItemList.Count);
            for (int i = 0; i < count; i++)
            {
                var info = m_ItemList[m_ItemList.Count - 1];
                info.item.transform.SetAsFirstSibling();
                m_ItemList.RemoveAt(m_ItemList.Count - 1);
                m_ItemList.Insert(0, info);
            }
        }
        else if (startIndex > headIdx)
        {
            int count = Mathf.Min(startIndex - headIdx, m_ItemList.Count);
            for (int i = 0; i < count; i++)
            {
                var info = m_ItemList[0];
                info.item.transform.SetAsLastSibling();
                m_ItemList.RemoveAt(0);
                m_ItemList.Add(info);
            }
        }

        // ---- 定位：计算位置、更新索引、派发事件 ----
        for (int i = 0; i < m_ItemList.Count; i++)
        {
            var data = m_ItemList[i];
            var rect = data.item;
            int continuousIdx = startIndex + i;

            // Ouroboros 模式下数据索引取模，位置索引保持连续
            int dataIdx = m_Ouroboros ? ((continuousIdx % itemCount) + itemCount) % itemCount : continuousIdx;

            if (!m_Ouroboros && dataIdx >= itemCount)
            {
                if (rect.gameObject.activeSelf) rect.gameObject.SetActive(false);
                continue;
            }

            bool wasInactive = !rect.gameObject.activeSelf;
            if (wasInactive) rect.gameObject.SetActive(true);

            bool indexChanged = data.index != dataIdx;
            data.index = dataIdx;
            rect.anchoredPosition = posCalc(m_Ouroboros ? continuousIdx : dataIdx, i);
            rect.localScale = Vector3.one;

            // GridHorizontal 使用行数，其他布局使用列数
            int colsOrRows = LayoutStyle == LayoutType.GridHorizontal ? GetCachedRows() : GetCachedColumns();
            data.CellPosition = LayoutStyle == LayoutType.GridHorizontal
                ? new Vector2Int(dataIdx / colsOrRows, dataIdx % colsOrRows)
                : new Vector2Int(dataIdx % colsOrRows, dataIdx / colsOrRows);

            // 由子类派发具体的事件类型（增量模式下只重渲染数据索引变化或新激活的项）
            if (!deltaOnly || indexChanged || wasInactive)
                RaiseItemRendered(dataIdx, rect.gameObject, i);
        }
    }

    private int ClampStartIndex(int startIndex)
    {
        if (m_Ouroboros) return startIndex;
        if (itemCount <= 0 || m_ItemList.Count <= 0) return 0;
        return Mathf.Clamp(startIndex, 0, Mathf.Max(0, itemCount - m_ItemList.Count));
    }

    // ================================================================
    // 滚动导航
    // ================================================================
    public void ScrollToBottom()
    {
        if (m_Ouroboros)
        {
            float offset = itemCount * (LayoutStyle == LayoutType.Horizontal
                ? CellSize.x + Spacing.x
                : CellSize.y + Spacing.y);
            if (LayoutStyle == LayoutType.Horizontal)
                content.anchoredPosition = new Vector2(content.anchoredPosition.x - offset, content.anchoredPosition.y);
            else
                content.anchoredPosition = new Vector2(content.anchoredPosition.x, content.anchoredPosition.y + offset);
            RefreshItems();
            return;
        }

        if (LayoutStyle == LayoutType.Horizontal || LayoutStyle == LayoutType.GridHorizontal)
        {
            float viewportWidth = ((RectTransform)transform).rect.width;
            float contentWidth = content.rect.width;
            float maxX = -(contentWidth - viewportWidth);
            content.anchoredPosition = new Vector2(Mathf.Min(maxX, 0), content.anchoredPosition.y);
        }
        else
        {
            float viewportHeight = ((RectTransform)transform).rect.height;
            float contentHeight = content.rect.height;
            float maxY = contentHeight - viewportHeight;
            content.anchoredPosition = new Vector2(content.anchoredPosition.x, Mathf.Max(maxY, 0));
        }
        RefreshItems();
    }

    public void ScrollToTop()
    {
        if (m_Ouroboros)
        {
            float offset = itemCount * (LayoutStyle == LayoutType.Horizontal
                ? CellSize.x + Spacing.x
                : CellSize.y + Spacing.y);
            if (LayoutStyle == LayoutType.Horizontal)
                content.anchoredPosition = new Vector2(content.anchoredPosition.x + offset, content.anchoredPosition.y);
            else
                content.anchoredPosition = new Vector2(content.anchoredPosition.x, content.anchoredPosition.y - offset);
            RefreshItems();
            return;
        }
        content.anchoredPosition = Vector2.zero;
        RefreshItems();
    }

    public void ScrollToIndex(int index)
    {
        if (index < 0 || index >= itemCount)
        {
            Debug.LogWarning("Index out of range");
            return;
        }

        var viewport = (RectTransform)transform;
        Vector2 pos = Vector2.zero;

        switch (LayoutStyle)
        {
            case LayoutType.Vertical:
                pos.y = Padding.top + index * (CellSize.y + Spacing.y);
                if (!m_Ouroboros) pos.y = Mathf.Clamp(pos.y, 0, content.rect.height);
                break;
            case LayoutType.Horizontal:
                pos.x = -(Padding.left + index * (CellSize.x + Spacing.x));
                if (!m_Ouroboros) pos.x = Mathf.Clamp(pos.x, -(content.rect.width - viewport.rect.width), 0);
                break;
            case LayoutType.GridVertical:
                {
                    int row = index / GetCachedColumns();
                    pos.y = Padding.top + row * (CellSize.y + Spacing.y);
                    if (!m_Ouroboros) pos.y = Mathf.Clamp(pos.y, 0, content.rect.height);
                    break;
                }
            case LayoutType.GridHorizontal:
                {
                    int col = index / GetCachedRows();
                    pos.x = -(Padding.left + col * (CellSize.x + Spacing.x));
                    if (!m_Ouroboros) pos.x = Mathf.Clamp(pos.x, -(content.rect.width - viewport.rect.width), 0);
                    break;
                }
        }

        content.anchoredPosition = pos;
        RefreshItems();
    }

    // ================================================================
    // 可见性判断
    // ================================================================
    public bool ItemIsVisible(int index)
    {
        var visible = GetVisibleItems();
        for (int i = 0; i < visible.Count; i++)
        {
            if (visible[i].index == index) return true;
        }
        return false;
    }

#if UNITY_EDITOR
    private void OnDrawGizmos()
    {
        if (!Application.isPlaying) return;
        var visibleItems = GetVisibleItems();
        foreach (var item in visibleItems)
        {
            if (item?.item == null) continue;
            Gizmos.color = Color.green;
            Vector3 position = item.item.position;
            UnityEditor.Handles.Label(position, item.CellPosition.ToString(),
                new GUIStyle { normal = { textColor = Color.yellow } });
        }
    }
#endif
}

// ============================================================
// 非泛型 VirtualScrollRect
// ============================================================
public class ItemRenderer : UnityEvent<int, GameObject> { }

public sealed class VirtualScrollRect : VirtualScrollRectBase
{
    public ItemRenderer onItemRendered = new ItemRenderer();
    public UnityAction<int, GameObject> OnItemRendered;
    public UnityAction<int, IScrollItem> OnItemRenderedOfInterface;
    public UnityEvent<int, IScrollItem> onItemRenderedOfInterface = new UnityEvent<int, IScrollItem>();

    protected override ItemData CreateItemData() => new ItemData();

    protected override void RaiseItemRendered(int dataIndex, GameObject go, int listIndex)
    {
        onItemRendered?.Invoke(dataIndex, go);
        OnItemRendered?.Invoke(dataIndex, go);
        if (go.TryGetComponent(out IScrollItem scrollItem))
        {
            // scrollItem.SetData(dataIndex);
            onItemRenderedOfInterface?.Invoke(dataIndex, scrollItem);
            OnItemRenderedOfInterface?.Invoke(dataIndex, scrollItem);
        }
    }
}

// ============================================================
// 泛型 VirtualScrollRect<T> — 携带 UserData
// ============================================================
public sealed class VirtualScrollRect<T> : VirtualScrollRectBase
{
    [Serializable]
    public class ItemDataOfUserData : ItemData
    {
        public T UserData;
    }

    public class ItemRenderer : UnityEvent<int, GameObject, T> { }

    public ItemRenderer onItemRendered = new ItemRenderer();
    public UnityAction<int, GameObject, T> OnItemRendered;

    protected override ItemData CreateItemData() => new ItemDataOfUserData();

    protected override void RaiseItemRendered(int dataIndex, GameObject go, int listIndex)
    {
        var userData = ((ItemDataOfUserData)m_ItemList[listIndex]).UserData;
        onItemRendered?.Invoke(dataIndex, go, userData);
        OnItemRendered?.Invoke(dataIndex, go, userData);
    }
}
