#!/usr/bin/env bash
# 发布桌面端：产出一个可整目录拷贝/压缩分发的不依赖外部运行时的版本。
#
# 为什么不是单文件：WinUI 3 依赖 Windows App SDK 的原生 DLL 与 WinRT 元数据，
# PublishSingleFile 会把它们塞进 exe，启动时自解压，既慢又容易被杀软拦。
# 这里用「目录 + zip」——就是 VS 里“发布到文件夹”的等价物。
#
# 用法：bash publish.sh [输出目录]
set -euo pipefail
cd "$(dirname "$0")"

DOTNET="${DOTNET:-E:/dev/dotnet8/dotnet.exe}"
BASE="${1:-dist}"
CONFIG=Release
RID=win-x64

# 每次发布到一个新的时间戳目录：不删旧目录（避免误删，也方便回滚上一个版本）
OUT="$BASE/$(date +%Y%m%d-%H%M%S)"

echo "== 发布 $CONFIG / $RID -> $OUT =="

"$DOTNET" publish src/Lanhang.Desktop/Lanhang.Desktop.csproj \
  -c "$CONFIG" \
  -r "$RID" \
  --self-contained true \
  -p:WindowsAppSDKSelfContained=true \
  -p:WindowsPackageType=None \
  -p:DebugType=None \
  -p:DebugSymbols=false \
  -o "$OUT"

# 🔴 dotnet publish 不会带上 XAML 编译产物（*.xbf）与 resources.pri。
# 缺了它们，MainWindow.InitializeComponent() 会抛 XamlParseException，
# 表现是「弹窗启动失败」或「进程在跑但没有窗口」。
# 以 Release 的 build 输出为准，把发布目录里缺的文件补齐（-n 不覆盖已有文件）。
BIN="src/Lanhang.Desktop/bin/$CONFIG/net8.0-windows10.0.26100/$RID"
if [ -d "$BIN" ]; then
  cp -rn "$BIN"/. "$OUT"/ 2>/dev/null || true
fi

# 自检：没有 xbf 就说明补齐失败，直接报错而不是交出一个打不开的包
XBF=$(find "$OUT" -name "*.xbf" | wc -l)
if [ "$XBF" -eq 0 ]; then
  echo "❌ 发布目录里没有任何 .xbf（XAML 未编译进去），这个包会启动失败" >&2
  exit 1
fi

echo
echo "== 产物 =="
du -sh "$OUT" 2>/dev/null || true
echo "xbf: $XBF 个（含 App/MainWindow/Views/Resources）"
ls "$OUT" | head -12
echo
echo "运行：$OUT/Lanhang.Desktop.exe"
