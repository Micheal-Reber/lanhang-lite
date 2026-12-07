# 工作圈图片预览：放大缩小的调研与实现

调研时间 2026-10-28。对象：我们自己的 `moments/ImagePreviewActivity.kt` + `moments/ZoomImageView.kt`，
对照同源的 `github.com/Nuclear-Potatoes/lanhang-lite-miuix`（MIT，本地快照
`.workbuddy/tmp/miuix/`，它的 `ZoomImageView.kt` 256 行 / `ImagePreviewActivity.kt` 525 行）。

---

## 0. 结论

我们**已经有**双指捏合、拖动平移、双击 1x/2.5x、单击关闭、ViewPager2 多图左右翻。
问题不在「有没有」，而在三处手感细节，其中第一处是功能性缺陷：

| # | 现象 | 原因 | 处理 |
|---|---|---|---|
| 1 | **双指捏合时好时坏，甚至完全没反应** | ViewPager2 内部的 RecyclerView 判定横向拖动超过 touchSlop 就 `intercept`，事件不再下发；我们只在 `zoom()` 里 `requestDisallowInterceptTouchEvent`，那时已经被抢走了 | `ACTION_POINTER_DOWN` 一到就锁父容器 |
| 2 | 双击放大后，想看的那个角被推出屏幕 | 动画锚点固定 `width/2, height/2` | 放大锚在**指尖**，缩小锚在中心 |
| 3 | 反复双击十几次后回不到原比例 | 每帧 `curScale *= f` 把浮点误差乘进去 | 改「累计倍率」：`cum = 1+(total-1)*p`，每帧增量 = `cum/applied` |
| 4 | 放大看第 1 张 → 划走 → 划回来，还是放大且位置随机 | ViewPager2 保留左右各一页，矩阵状态没复位 | `onPageSelected` 时把**非当前页** `resetIfZoomed()` |

---

## 1. 为什么不引 PhotoView / subsampling-scale-image-view

判断依据还是第 5 节依赖守则（原生优先）：

- 我们的场景是**工作圈配图**（最大 1080 长边、十几张一屏），不是 4000 万像素扫描件；
- Framework 的 `Matrix` + `ScaleGestureDetector` + `GestureDetector` 已经够用，`ZoomImageView` 现在 200 行；
- PhotoView 已多年不维护，subsampling 那套（分块解码 + 区域加载）为超大图服务，会引入几 MB；
- 结论：**自己写**，且只写用到的那部分。

## 2. 手势口径（对齐用户已经习惯的相册）

| 手势 | 行为 |
|---|---|
| 双指捏合 | 以捏合中心为锚缩放，范围 `fitCenter` ~ 8× |
| 单指拖动 | 仅在放大态平移；平移时**不允许父容器翻页** |
| 双击 | 未放大 → 放大到 2.5×（锚在指尖）；已放大 → 回到 fitCenter（锚在中心） |
| 单击 | 关闭预览（`onSingleTapConfirmed`，双击不会误触发关闭） |
| 左右滑 | 未放大时翻页（ViewPager2 原生），放大时交给平移 |

## 3. 代码落点

- `ZoomImageView`：公开 `isZoomed`、`resetIfZoomed()`；`onTouchEvent` 增加
  `ACTION_POINTER_DOWN → requestDisallowInterceptTouchEvent(true)`、
  `ACTION_UP/CANCEL → false`；`animateScaleTo(target, fx, fy)` 改成累计倍率 + 分轴锚点。
- `ImagePreviewActivity`：`onPageSelected` 里 `resetOtherPages(position)` —— 遍历 ViewPager2 内部
  `RecyclerView` 的 child，把 `bindingAdapterPosition != current` 的那些 `ZoomImageView` 复位。
- 预览仍取 `MediaItem.url`（原图），九宫格取 `displayUrl`（缩略图）；两者分开是有意的：
  拿缩略图去放 8 倍只会得到马赛克。

## 4. 明确没做（以及为什么）

| 项 | 不做理由 |
|---|---|
| 拖拽下滑关闭 | 要在 `ViewPager2` 的 **child** 里做（父容器拿不到事件），等于再包一层 `DragDismissLayout`；现在单击即关，收益不抵改动面，先记在待办 |
| 长按保存图片 | 需要 `MediaStore` 写入；minSdk 26 在 API<29 上还要 `WRITE_EXTERNAL_STORAGE` 权限，属于新的用户可见权限，得单独批 |
| 平移惯性（fling） | 图片是静态的，松手停住比继续滑更符合直觉；相册里那条惯性来自列表滚动，不是图片本身 |
| 放大到边缘后继续翻页 | 需要在 `onScroll` 里做「是否已到边界」判定并把事件还给 pager；边界判定错了会变成「想看边缘却被翻页」，风险大于收益，暂时整页锁定 |
| 大图分段解码 | 服务端没有超大图，先不做 |

## 5. 待真机确认

1. 双指捏合在 ViewPager2 里是否稳定（本次核心修复项）；
2. 双击落点是否真的放大到指尖那块（对着九宫格里靠边的图试，最容易看出差别）；
3. 放大第 1 张 → 划到第 2 张 → 划回第 1 张，是否已恢复 fitCenter。
