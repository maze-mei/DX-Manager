import io.github.mazemei.dxmnativedex.PhoneCurtainState;

public final class PhoneCurtainStateTests {
    private static final class Fake implements PhoneCurtainState.Platform {
        boolean enabled, interactive = true, available = true, ours = true, failAfterEnable;
        int enables, disables, shows;
        public boolean enabled() { return enabled; }
        public boolean interactive() { return interactive; }
        public boolean available() { return available; }
        public boolean ours() { return ours; }
        public void enable() throws Exception { enabled = true; enables++; if (failAfterEnable) throw new Exception("partial write"); }
        public void disable() { enabled = false; disables++; }
        public void showPanel() { shows++; }
    }
    public static void run() throws Exception {
        Fake p = new Fake(); PhoneCurtainState state = new PhoneCurtainState(p);
        NativeDexTests.check(state.hide() && p.enabled, "curtain owns a successful hide request");
        state.hide(); NativeDexTests.check(p.enables == 1, "an unchanged hide never reapplies a curtain");
        state.show(); NativeDexTests.check(!p.enabled && p.disables == 1 && p.shows == 1, "passive release removes the curtain without changing power");
        state.show(); NativeDexTests.check(p.disables == 1 && p.shows == 1, "cleanup is idempotent");
        state.hide();state.showRequested();
        NativeDexTests.check(!p.enabled&&p.shows==3,"explicit user show still normalizes the interactive panel");
        p = new Fake(); p.available = false; state = new PhoneCurtainState(p);
        NativeDexTests.check(!state.hide() && p.enables == 0 && p.shows == 0, "unsupported curtain never hides a phone");
        p = new Fake(); p.enabled = true; p.ours = false; state = new PhoneCurtainState(p);
        boolean refused = false; try { state.hide(); } catch (IllegalStateException expected) { refused = true; }
        state.show(); NativeDexTests.check(refused && p.enabled && p.disables == 0, "an existing foreign curtain is preserved");
        p = new Fake(); p.interactive = false; state = new PhoneCurtainState(p);
        refused = false; try { state.hide(); } catch (IllegalStateException expected) { refused = true; }
        state.showRequested(); NativeDexTests.check(refused && p.enables == 0 && p.shows == 0, "screen shortcuts do not wake or unlock an asleep phone");
        p = new Fake(); p.failAfterEnable = true; state = new PhoneCurtainState(p);
        try { state.hide(); } catch (Exception expected) { }
        NativeDexTests.check(!p.enabled && p.disables == 1, "partial curtain failure releases the owned token");
        p = new Fake(); state = new PhoneCurtainState(p); state.hide(); p.ours = false;
        state.show(); NativeDexTests.check(p.enabled && p.disables == 0, "a later curtain owned by another app is preserved");
        p = new Fake(); state = new PhoneCurtainState(p); state.hide(); p.enabled = false; p.interactive = false;
        int shows = p.shows; state.show();
        NativeDexTests.check(p.disables == 0 && p.shows == shows, "hardware lock during curtain is not undone on disconnect");
        p = new Fake(); state = new PhoneCurtainState(p); state.showRequested();
        NativeDexTests.check(p.shows == 1 && p.disables == 0, "explicit show also restores a panel before the first curtain");
    }
}
