package io.github.mazemei.dxmnativedex;

import android.graphics.Rect;
import java.lang.reflect.Field;
import java.lang.reflect.Method;

/** An opaque, touch-blocking surface on display0 only. Never changes display power or timing. */
public final class PhoneCurtainOverlay {
    private final String name;
    private Object layer, transaction;
    private boolean shown;
    private int layerStack = -1;
    private static final int COVER_SIZE = 16384;
    public PhoneCurtainOverlay(String owner) { name = "DXM-Phone-Curtain-" + NativeIdentity.validate(owner); }
    private static Object invoke(Object target, String name, Class<?>[] types, Object... values) throws Exception {
        Method method = target.getClass().getMethod(name, types); method.setAccessible(true);
        return method.invoke(target, values);
    }
    private static Object primaryDisplay() throws Exception {
        Class<?> global = Class.forName("android.hardware.display.DisplayManagerGlobal");
        Method get = global.getDeclaredMethod("getInstance"); get.setAccessible(true);
        Object info = invoke(get.invoke(null), "getDisplayInfo", new Class<?>[]{int.class}, 0);
        if (info == null) throw new IllegalStateException("Phone display0 is unavailable.");
        return info;
    }
    private static int value(Object object, String name) throws Exception { return object.getClass().getField(name).getInt(object); }
    private static void field(Object object, String name, Object value) throws Exception {
        Field field = object.getClass().getField(name); field.set(object, value);
    }
    public boolean isShown() throws Exception {
        return shown && layer != null && (Boolean) invoke(layer, "isValid", new Class<?>[0]);
    }
    public String diagnostic() throws Exception {
        boolean active = isShown();
        return "overlay=" + active + ";display=0;layerStack=" + layerStack + ";touchSinkSubmitted=" + active;
    }
    public void show() throws Exception {
        if (isShown()) return;
        close();
        Object display = primaryDisplay();
        if (value(display, "logicalWidth") < 1 || value(display, "logicalHeight") < 1)
            throw new IllegalStateException("Phone display geometry is invalid.");
        Class<?> surface = Class.forName("android.view.SurfaceControl");
        try {
            Object builder = Class.forName("android.view.SurfaceControl$Builder").getConstructor().newInstance();
            invoke(builder, "setName", new Class<?>[]{String.class}, name);
            invoke(builder, "setColorLayer", new Class<?>[0]);
            invoke(builder, "setHidden", new Class<?>[]{boolean.class}, true);
            layer = invoke(builder, "build", new Class<?>[0]);
            transaction = Class.forName("android.view.SurfaceControl$Transaction").getConstructor().newInstance();
            layerStack = value(display, "layerStack");
            invoke(transaction, "setLayerStack", new Class<?>[]{surface, int.class}, layer, layerStack);
            invoke(transaction, "setLayer", new Class<?>[]{surface, int.class}, layer, Integer.MAX_VALUE);
            invoke(transaction, "setPosition", new Class<?>[]{surface, float.class, float.class}, layer, 0f, 0f);
            invoke(transaction, "setCrop", new Class<?>[]{surface, Rect.class}, layer, new Rect(0, 0, COVER_SIZE, COVER_SIZE));
            invoke(transaction, "setColor", new Class<?>[]{surface, float[].class}, layer, new float[]{0f, 0f, 0f});
            invoke(transaction, "setAlpha", new Class<?>[]{surface, float.class}, layer, 1f);

            // A non-focusable input sink prevents taps passing through the black surface.
            // NO_INPUT_CHANNEL sinks are also used by Android's ActivityRecordInputSink.
            Class<?> handle = Class.forName("android.view.InputWindowHandle");
            Object input = handle.getConstructor(Class.forName("android.view.InputApplicationHandle"), int.class).newInstance(null, 0);
            Class<?> config = Class.forName("android.os.InputConfig");
            field(input, "name", name);
            field(input, "ownerPid", android.os.Process.myPid()); field(input, "ownerUid", android.os.Process.myUid());
            field(input, "layoutParamsType", Class.forName("android.view.WindowManager$LayoutParams").getField("TYPE_INPUT_CONSUMER").getInt(null));
            field(input, "inputConfig", config.getField("NOT_FOCUSABLE").getInt(null) | config.getField("NO_INPUT_CHANNEL").getInt(null));
            field(input, "replaceTouchableRegionWithCrop", true);
            invoke(transaction, "setInputWindowInfo", new Class<?>[]{surface, handle}, layer, input);
            invoke(transaction, "show", new Class<?>[]{surface}, layer);
            invoke(transaction, "apply", new Class<?>[]{boolean.class}, true);
            shown = true;
            if (!isShown()) throw new IllegalStateException("Phone curtain surface was not committed.");
        } catch (Exception error) {
            try { close(); } catch (Exception ignored) { }
            throw error;
        }
    }
    public void refreshDisplay() throws Exception {
        if (!shown) return;
        int current = value(primaryDisplay(), "layerStack");
        if (current == layerStack) return;
        Class<?> surface = Class.forName("android.view.SurfaceControl");
        invoke(transaction, "setLayerStack", new Class<?>[]{surface, int.class}, layer, current);
        invoke(transaction, "apply", new Class<?>[]{boolean.class}, true); layerStack = current;
    }
    public void close() throws Exception {
        shown = false;
        Object owned = layer, tx = transaction;
        layer = null; transaction = null; layerStack = -1;
        try {
            if (owned != null && tx != null) {
                invoke(tx, "remove", new Class<?>[]{Class.forName("android.view.SurfaceControl")}, owned);
                invoke(tx, "apply", new Class<?>[]{boolean.class}, true);
            }
        } finally {
            try { if (owned != null) invoke(owned, "release", new Class<?>[0]); }
            finally { if (tx != null) invoke(tx, "close", new Class<?>[0]); }
        }
    }
}
