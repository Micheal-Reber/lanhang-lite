import com.google.zxing.BarcodeFormat;
import com.google.zxing.BinaryBitmap;
import com.google.zxing.DecodeHintType;
import com.google.zxing.EncodeHintType;
import com.google.zxing.RGBLuminanceSource;
import com.google.zxing.Result;
import com.google.zxing.common.BitMatrix;
import com.google.zxing.common.HybridBinarizer;
import com.google.zxing.oned.Code128Reader;
import com.google.zxing.oned.Code128Writer;
import com.google.zxing.qrcode.QRCodeReader;
import com.google.zxing.qrcode.QRCodeWriter;
import com.google.zxing.qrcode.decoder.ErrorCorrectionLevel;

import java.util.EnumMap;
import java.util.Map;
import java.util.Random;

/**
 * 校验 IdCardCodec 用到的 ZXing 参数组合能否「编码后再解码」还原原文。
 * 与 App 内 IdCardCodec 保持同一套 hints（L 级 / UTF-8 / MARGIN=2；CODE_128 / MARGIN=0）。
 *
 * 为什么需要它：二维码参数错（纠错级别、静区、尺寸取值）不会抛异常，只会静默产出一张
 * 「人眼看着正常、扫码枪读不出」的图。这个脚本一次跑完 9 个用例，顺带报出每模块占几个
 * 物理像素（<3 就该把控件尺寸调大）。
 *
 * 用法（不需要装任何依赖，jar 来自 Gradle 缓存，不进包）：
 * <pre>
 *   JAR=$(ls ~/.gradle/caches/modules-2/files-2.1/com.google.zxing/core/3.5.3/*/core-3.5.3.jar)
 *   javac -encoding UTF-8 -cp "$JAR" -d /tmp tools/IdCardCheck.java
 *   java -cp "$JAR:/tmp" IdCardCheck
 * </pre>
 * 全部用例打印 [PASS] 且最后输出 ALL PASS 才算通过（退出码非 0 即失败）。
 */
public class IdCardCheck {

    static int failures = 0;

    public static void main(String[] args) {
        // 1) 二维码：350 字符、ASCII base64ish，模拟 app:// token
        String token = fakeToken(350);
        for (int side : new int[]{720, 660, 480}) {
            qrRoundTrip(token, side, false, "QR " + side + "px L");
        }
        // 2) M 级（高纠错备选路径）
        qrRoundTrip(token, 720, true, "QR 720px M");
        // 3) 版本边界：100 / 400 / 900 字符
        for (int len : new int[]{100, 400, 900}) {
            qrRoundTrip(fakeToken(len), 720, false, "QR len=" + len);
        }
        // 4) 条形码：学号
        barcodeRoundTrip("24085322@stu.nchu.edu.cn", 900, 220);
        barcodeRoundTrip("24085322", 600, 180);
        System.out.println(failures == 0 ? "ALL PASS" : ("FAILURES: " + failures));
        if (failures > 0) System.exit(1);
    }

    static String fakeToken(int len) {
        // 与实测一致：前缀 app:// + base64ish 正文，纯 ASCII
        String alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/=";
        Random rnd = new Random(42);
        StringBuilder sb = new StringBuilder("app://");
        while (sb.length() < len) sb.append(alphabet.charAt(rnd.nextInt(alphabet.length())));
        return sb.toString();
    }

    static void qrRoundTrip(String text, int side, boolean highEc, String label) {
        try {
            Map<EncodeHintType, Object> hints = new EnumMap<>(EncodeHintType.class);
            hints.put(EncodeHintType.CHARACTER_SET, "UTF-8");
            hints.put(EncodeHintType.ERROR_CORRECTION,
                    highEc ? ErrorCorrectionLevel.M : ErrorCorrectionLevel.L);
            hints.put(EncodeHintType.MARGIN, 2);

            BitMatrix bits = new QRCodeWriter().encode(text, BarcodeFormat.QR_CODE, side, side, hints);
            int[] px = toPixels(bits);

            Map<DecodeHintType, Object> dh = new EnumMap<>(DecodeHintType.class);
            dh.put(DecodeHintType.TRY_HARDER, Boolean.TRUE);
            Result r = new QRCodeReader().decode(
                    new BinaryBitmap(new HybridBinarizer(
                            new RGBLuminanceSource(bits.getWidth(), bits.getHeight(), px))), dh);

            boolean ok = text.equals(r.getText());
            String extra = ok ? "" : "  <-- MISMATCH len " + r.getText().length() + " vs " + text.length();
            int unit = minRun(bits);
            report(label, ok, "matrix=" + bits.getWidth() + "x" + bits.getHeight()
                    + " modulePx=" + unit
                    + " modules=" + (unit > 0 ? (bits.getWidth() - 4 * unit) / unit : 0)
                    + extra);
        } catch (Exception e) {
            report(label, false, e.getClass().getSimpleName() + ": " + e.getMessage());
        }
    }

    /**
     * 中间行的最小连续同色段长度 = 单个模块的像素宽度。
     * 静区是 2 模块白边，所以扣掉两侧 2*unit 才是模块总数。
     */
    static int minRun(BitMatrix bits) {
        int w = bits.getWidth();
        int y = bits.getHeight() / 2;
        int min = Integer.MAX_VALUE;
        int run = 1;
        boolean cur = bits.get(0, y);
        for (int x = 1; x < w; x++) {
            boolean v = bits.get(x, y);
            if (v == cur) {
                run++;
            } else {
                min = Math.min(min, run);
                run = 1;
                cur = v;
            }
        }
        min = Math.min(min, run);
        return min == Integer.MAX_VALUE ? 0 : min;
    }

    static void barcodeRoundTrip(String text, int width, int height) {
        try {
            Map<EncodeHintType, Object> hints = new EnumMap<>(EncodeHintType.class);
            hints.put(EncodeHintType.CHARACTER_SET, "UTF-8");
            hints.put(EncodeHintType.MARGIN, 0);

            BitMatrix bits = new Code128Writer().encode(text, BarcodeFormat.CODE_128, width, height, hints);
            int[] px = toPixels(bits);

            Map<DecodeHintType, Object> dh = new EnumMap<>(DecodeHintType.class);
            dh.put(DecodeHintType.TRY_HARDER, Boolean.TRUE);
            Result r = new Code128Reader().decode(
                    new BinaryBitmap(new HybridBinarizer(
                            new RGBLuminanceSource(bits.getWidth(), bits.getHeight(), px))), dh);

            boolean ok = text.equals(r.getText());
            String extra = ok ? "" : "  <-- MISMATCH '" + r.getText() + "'";
            report("CODE128 " + width + "px " + text, ok,
                    "matrix=" + bits.getWidth() + "x" + bits.getHeight() + extra);
        } catch (Exception e) {
            report("CODE128 " + text, false, e.getClass().getSimpleName() + ": " + e.getMessage());
        }
    }

    static int[] toPixels(BitMatrix bits) {
        int w = bits.getWidth(), h = bits.getHeight();
        int[] px = new int[w * h];
        for (int y = 0; y < h; y++) {
            for (int x = 0; x < w; x++) {
                px[y * w + x] = bits.get(x, y) ? 0xFF000000 : 0xFFFFFFFF;
            }
        }
        return px;
    }

    static void report(String label, boolean ok, String detail) {
        if (!ok) failures++;
        System.out.println((ok ? "[PASS] " : "[FAIL] ") + label + "  " + detail);
    }
}
