import io.github.mazemei.dxmnativedex.NativeRefreshRate;
import io.github.mazemei.dxmnativedex.NativeRetentionState;
import java.util.Properties;
import java.util.function.Consumer;

public final class NativeRefreshRateTests {
    private static void check(boolean ok,String name){NativeDexTests.check(ok,name);}
    private static NativeRefreshRate.Snapshot policy(int max){
        NativeRefreshRate.Snapshot s=new NativeRefreshRate.Snapshot();s.physicalId=123;s.width=1440;s.height=3120;s.targetMode=0;s.supported=true;
        s.fields.put("defaultMode","0");s.fields.put("allowGroupSwitching","false");
        for(String group:new String[]{"primaryRanges","appRequestRanges"})for(String kind:new String[]{"physical","render"}){s.fields.put(group+"."+kind+".min","1.0");s.fields.put(group+"."+kind+".max",Float.toString(max));}return s;
    }
    private static final class Fake implements NativeRefreshRate.Platform {
        NativeRefreshRate.Snapshot value=policy(120);Properties record=new Properties();int writes;boolean reject;
        public NativeRefreshRate.Snapshot read(){return value.copy();}
        public NativeRefreshRate.Snapshot read(long id){if(id!=value.physicalId)throw new IllegalStateException("Different display");return read();}
        public void write(NativeRefreshRate.Snapshot expected,NativeRefreshRate.Snapshot next){
            if(!expected.samePolicy(value))throw new IllegalStateException("Changed before write");
            writes++;value=next.copy();if(reject)throw new IllegalStateException("Rejected after apply");
        }
        public Properties readRecord(){Properties p=new Properties();p.putAll(record);return p;}
        public void update(Consumer<Properties> action){action.accept(record);}
        NativeRefreshRate controller(){return new NativeRefreshRate(this,new NativeRefreshRate.Store(){public Properties read(){return readRecord();}public void update(Consumer<Properties> action){Fake.this.update(action);}},s->{});}
    }
    public static void run() throws Exception {
        Fake f=new Fake();NativeRefreshRate r=f.controller();r.captureStartup(f.record);f.value=policy(60);r.captureNative(f.record);
        check("ON".equals(r.configure(true))&&f.writes==1,"native 120 applies the current-resolution policy exactly once");
        for(int i=0;i<20;i++)r.configure(true);
        check(f.writes==1,"repeated viewer/heartbeat demand never periodically rewrites refresh policy");
        check("OFF".equals(r.configure(false))&&f.value.samePolicy(policy(60)),"last high-FPS window restores native 60 policy without removing DeX");
        check(r.restore(true)&&f.value.samePolicy(policy(120)),"full cleanup after last window still restores the startup policy");
        f.value=policy(60);
        r.configure(true);check(r.restore(true)&&f.value.samePolicy(policy(120)),"whole-session cleanup restores the pre-DeX policy");
        f.value=policy(48);r.configure(true);r.restore(true);
        check(f.value.samePolicy(policy(48)),"external changes before a high demand survive whole-session cleanup");
        f.value=policy(60);r.configure(true);r.configure(false);f.value=policy(48);r.restore(true);
        check(f.value.samePolicy(policy(48)),"an external change after the last window supersedes deferred startup recovery");
        r.configure(true);f.value=policy(48);int before=f.writes;
        check("UNSUPPORTED".equals(r.configure(true))&&f.writes==before,"reattachment does not falsely confirm or overwrite a later OS refresh policy");
        r.restore(true);
        check(f.writes==before&&f.value.samePolicy(policy(48)),"cleanup preserves a subsequent OS/user refresh policy");
        f=new Fake();r=f.controller();r.captureStartup(f.record);f.value=policy(60);r.captureNative(f.record);r.configure(true);
        Properties disk=new Properties();java.io.ByteArrayOutputStream out=new java.io.ByteArrayOutputStream();f.record.store(out,"fixture");disk.load(new java.io.ByteArrayInputStream(out.toByteArray()));f.record=disk;
        NativeRefreshRate recovered=f.controller();check(recovered.restore(true)&&f.value.samePolicy(policy(120)),"independent recovery restores policy from the durable journal");
        f=new Fake();r=f.controller();r.captureStartup(f.record);f.value.supported=false;
        check("UNSUPPORTED".equals(r.configure(true))&&f.writes==0,"an unsupported panel never receives a refresh write");
        NativeRetentionState state=new NativeRetentionState(30,0);long old=state.attach(1),current=state.attach(2);final int[] calls={0};
        check("STALE".equals(state.refresh(old,()->{calls[0]++;return "ON";}))&&calls[0]==0,"an old native connection cannot change a replacement owner's refresh policy");
        check("ON".equals(state.refresh(current,()->{calls[0]++;return "ON";}))&&calls[0]==1,"current native connection can configure high refresh");
        state.detach(current,3);check("STALE".equals(state.refresh(current,()->"OFF")),"a detached client cannot restore an active replacement policy");
        Fake offline=new Fake();NativeRefreshRate policy=offline.controller();
        policy.captureStartup(offline.record);offline.value=policy(60);policy.captureNative(offline.record);policy.configure(true);
        state.releaseDisconnected(()->policy.configure(false));
        state.releaseDisconnected(()->{throw new AssertionError("Repeated offline recovery");});
        check(offline.value.samePolicy(policy(60))&&!state.tick(1000),"disconnect releases 120 while retaining the native display");
        check(offline.controller().restore(true)&&offline.value.samePolicy(policy(120)),"guardian restores startup policy after offline grace");
        long first=state.attach(1100);state.detach(first,1200);state.attach(1300);
        state.releaseDisconnected(()->{throw new AssertionError("Old disconnect reached replacement");});
        check(state.connected(),"a newer owner cancels stale deferred recovery");
        state.tick(6400);state.releaseDisconnected(()->calls[0]++);
        check(calls[0]==2,"missing heartbeat releases the override without waiting for PC commands");
        long slow=state.attach(7000);
        java.util.concurrent.CountDownLatch writing=new java.util.concurrent.CountDownLatch(1),resume=new java.util.concurrent.CountDownLatch(1);
        java.util.concurrent.FutureTask<String> request=new java.util.concurrent.FutureTask<>(()->state.refresh(slow,()->{
            writing.countDown();resume.await(3,java.util.concurrent.TimeUnit.SECONDS);return "ON";}));
        new Thread(request).start();
        check(writing.await(2,java.util.concurrent.TimeUnit.SECONDS),"slow refresh started");
        state.detach(slow,7001);resume.countDown();
        check("STALE".equals(request.get())&&!state.connected(),"lifetime updates do not wait for a blocked refresh writer");
    }
}
