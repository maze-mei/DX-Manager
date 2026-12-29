package io.github.mazemei.dxmnativedex;

import android.os.IBinder;
import java.lang.reflect.Method;

/** Owns our display0 black surface; never enters Samsung DOZE or changes its curtain flag. */
public final class PhoneScreenCurtain {
    private final Object power;
    private final Object windowManager;
    private final Method keyguardLocked;
    private final PhoneCurtainState state;
    private final PhoneCurtainOverlay overlay;

    public PhoneScreenCurtain(String owner) throws Exception {
        overlay = new PhoneCurtainOverlay(owner);
        Object binder = call(Class.forName("android.os.ServiceManager"), null, "getService",
            new Class<?>[]{String.class}, "power");
        power = call(Class.forName("android.os.IPowerManager$Stub"), null, "asInterface",
            new Class<?>[]{IBinder.class}, binder);
        Object windows=call(Class.forName("android.os.ServiceManager"),null,"getService",new Class<?>[]{String.class},"window");
        windowManager=call(Class.forName("android.view.IWindowManager$Stub"),null,"asInterface",new Class<?>[]{IBinder.class},windows);
        Class<?> wm=Class.forName("android.view.IWindowManager");
        Method locked;
        try { locked=wm.getMethod("isKeyguardLocked",int.class); }
        catch (NoSuchMethodException older) { locked=wm.getMethod("isKeyguardLocked"); }
        keyguardLocked=locked;
        state = new PhoneCurtainState(new PhoneCurtainState.Platform() {
            public boolean enabled() throws Exception { return PhoneScreenCurtain.this.enabled(); }
            public boolean interactive() throws Exception { return PhoneScreenCurtain.this.interactive(); }
            public boolean available() throws Exception { return !foreignCurtain(); }
            public boolean ours() throws Exception { return overlay.isShown(); }
            public void enable() throws Exception { overlay.show(); }
            public void disable() throws Exception { overlay.close(); }
            public void showPanel() throws Exception { PhoneScreenCurtain.this.showPanel(); }
        });
    }
    private static Object call(Class<?> type, Object instance, String name, Class<?>[] signature,
        Object... args) throws Exception {
        Method method = type.getDeclaredMethod(name, signature);
        method.setAccessible(true);
        return method.invoke(instance, args);
    }
    private Object invoke(String name, Class<?>[] signature, Object... args) throws Exception {
        Method method = power.getClass().getMethod(name, signature);
        method.setAccessible(true);
        return method.invoke(power, args);
    }
    public boolean enabled() throws Exception {
        return overlay.isShown();
    }
    private boolean interactive() throws Exception {
        if(!(Boolean)invoke("isInteractive",new Class<?>[0]))return false;
        return !(Boolean)(keyguardLocked.getParameterCount()==0
            ? keyguardLocked.invoke(windowManager) : keyguardLocked.invoke(windowManager,0));
    }
    private boolean foreignCurtain() throws Exception {
        try { return (Boolean) invoke("isScreenCurtainEnabled", new Class<?>[0]); }
        catch (NoSuchMethodException older) { return false; }
    }
    private void showPanel() throws Exception {
        if (!interactive() || foreignCurtain()) return;
        long id = new NativeRefreshPlatform().primaryPhysicalId();
        Class<?> surface = Class.forName("android.view.SurfaceControl");
        Object display = call(surface, null, "getPhysicalDisplayToken", new Class<?>[]{long.class}, id);
        if (display == null) throw new IllegalStateException("Phone panel is unavailable.");
        call(surface, null, "setDisplayPowerMode", new Class<?>[]{IBinder.class, int.class}, display, 2);
    }
    public boolean hide() throws Exception { return state.hide(); }
    public void show() throws Exception { try { state.show(); } finally { overlay.close(); } }
    public void showRequested() throws Exception { try { state.showRequested(); } finally { overlay.close(); } }
    public boolean synchronize() throws Exception {
        if (!enabled()) return false;
        if (!interactive() || foreignCurtain()) { show(); return false; }
        overlay.refreshDisplay(); return enabled();
    }
    public String diagnostic() throws Exception {
        return overlay.diagnostic() + ";interactive=" + interactive() + ";darkening=opaque-surface";
    }
}
