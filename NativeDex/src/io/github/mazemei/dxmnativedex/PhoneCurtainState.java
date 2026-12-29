package io.github.mazemei.dxmnativedex;

/** Testable ownership rules, independent of hidden Samsung APIs. */
public final class PhoneCurtainState {
    public interface Platform {
        boolean enabled() throws Exception;
        boolean interactive() throws Exception;
        boolean available() throws Exception;
        boolean ours() throws Exception;
        void enable() throws Exception;
        void disable() throws Exception;
        void showPanel() throws Exception;
    }
    private final Platform platform;
    private boolean owned;
    public PhoneCurtainState(Platform platform) { this.platform = platform; }
    public boolean hide() throws Exception {
        if (owned && platform.enabled() && platform.ours()) return true;
        owned = false;
        if (platform.enabled()) throw new IllegalStateException("Another screen curtain is active.");
        if (!platform.interactive()) throw new IllegalStateException("The phone is asleep or locked.");
        if (!platform.available()) return false;
        owned = true;
        try {
            platform.showPanel(); platform.enable();
            if (!platform.enabled()) throw new IllegalStateException("Phone curtain surface was not committed.");
            return true;
        } catch (Exception error) {
            try { show(); } catch (Exception ignored) { }
            throw error;
        }
    }
    public void show() throws Exception {
        if (!owned) return;
        if (platform.enabled() && !platform.ours()) { owned = false; return; }
        if (platform.enabled()) platform.disable();
        if (platform.enabled()) throw new IllegalStateException("Screen curtain release was not confirmed.");
        owned = false;
    }
    public void showRequested() throws Exception {
        show();
        if (platform.interactive() && !platform.enabled() && platform.available()) platform.showPanel();
    }
}
