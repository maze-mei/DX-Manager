package io.github.mazemei.dxmnativedex;

import java.util.LinkedHashMap;
import java.util.Map;
import java.util.Properties;
import java.util.function.Consumer;

/** Session-owned, one-time phone timing policy. No pacesetter calls or persistent Android settings. */
public final class NativeRefreshRate {
    public interface Platform {
        Snapshot read() throws Exception;
        Snapshot read(long physicalId) throws Exception;
        void write(Snapshot expected, Snapshot value) throws Exception;
    }
    public interface Store {
        Properties read() throws Exception;
        void update(Consumer<Properties> mutation) throws Exception;
    }
    public static final class Snapshot {
        public long physicalId;
        public int width,height,targetMode;
        public boolean supported;
        public final Map<String,String> fields=new LinkedHashMap<>();
        public Snapshot copy(){Snapshot s=new Snapshot();s.physicalId=physicalId;s.width=width;s.height=height;s.targetMode=targetMode;s.supported=supported;s.fields.putAll(fields);return s;}
        public Snapshot pinned(){
            if(!supported)throw new IllegalStateException("This phone has no same-resolution 120 Hz mode.");
            Snapshot s=copy();s.fields.put("defaultMode",Integer.toString(targetMode));
            for(String key:s.fields.keySet())if(key.endsWith(".min")||key.endsWith("RateMin"))s.fields.put(key,"119.5");else if(key.endsWith(".max")||key.endsWith("RateMax"))s.fields.put(key,"120.5");
            return s;
        }
        public boolean samePolicy(Snapshot other){return other!=null&&physicalId==other.physicalId&&width==other.width&&height==other.height&&fields.equals(other.fields);}
        public void save(Properties p,String prefix){
            p.setProperty(prefix+"id",Long.toUnsignedString(physicalId));p.setProperty(prefix+"width",Integer.toString(width));p.setProperty(prefix+"height",Integer.toString(height));p.setProperty(prefix+"target",Integer.toString(targetMode));p.setProperty(prefix+"supported",Boolean.toString(supported));
            p.setProperty(prefix+"keys",String.join(",",fields.keySet()));for(Map.Entry<String,String> f:fields.entrySet())p.setProperty(prefix+"field."+f.getKey(),f.getValue());
        }
        public static Snapshot load(Properties p,String prefix){
            if(p.getProperty(prefix+"id")==null)return null;
            Snapshot s=new Snapshot();s.physicalId=Long.parseUnsignedLong(p.getProperty(prefix+"id"));s.width=Integer.parseInt(p.getProperty(prefix+"width"));s.height=Integer.parseInt(p.getProperty(prefix+"height"));s.targetMode=Integer.parseInt(p.getProperty(prefix+"target"));s.supported=Boolean.parseBoolean(p.getProperty(prefix+"supported"));
            if(s.width<=0||s.height<=0||s.width>16384||s.height>16384)throw new IllegalArgumentException("Invalid saved refresh geometry.");
            for(String key:p.getProperty(prefix+"keys","").split(",")){
                if(!key.matches("defaultMode|allowGroupSwitching|(?:primaryRanges|appRequestRanges)\\.(?:physical|render)\\.(?:min|max)|(?:primary|appRequest)RefreshRate(?:Min|Max)"))throw new IllegalArgumentException("Invalid saved refresh field.");
                String value=p.getProperty(prefix+"field."+key);if(value==null)throw new IllegalArgumentException("Missing saved refresh field.");s.fields.put(key,value);
            }
            return s;
        }
    }
    private static final String ACTIVE="refresh.active",START="refresh.start.",BEFORE="refresh.before.",APPLIED="refresh.applied.";
    private static final String NATIVE="refresh.native.", PENDING="refresh.pendingStartup";
    public static boolean needsRecovery(Properties record){
        return Boolean.parseBoolean(record.getProperty(ACTIVE))||Boolean.parseBoolean(record.getProperty(PENDING));
    }
    private final Platform platform;
    private final Store store;
    private final Consumer<String> log;
    public NativeRefreshRate(Platform platform,Store store,Consumer<String> log){this.platform=platform;this.store=store;this.log=log;}
    public void captureStartup(Properties record){try{platform.read().save(record,START);}catch(Exception e){log.accept("RefreshRate unavailable "+e.getClass().getSimpleName());}}
    public void captureNative(Properties record){try{platform.read().save(record,NATIVE);}catch(Exception e){log.accept("Native baseline unavailable; restore pre-override only");}}
    public synchronized String configure(boolean high) {
        try{
            Properties record=store.read();if(record==null)throw new IllegalStateException("Native refresh ownership is unavailable.");
            boolean active=Boolean.parseBoolean(record.getProperty(ACTIVE));
            if(!high){if(active)restore(false);return "OFF";}
            if(active){
                Snapshot applied=Snapshot.load(record,APPLIED);
                if(applied!=null&&applied.samePolicy(platform.read()))return "ON";
                log.accept("RefreshRate request declined; Android or the user changed the active policy");return "UNSUPPORTED";
            }
            Snapshot before=platform.read(),applied=before.pinned();
            if(Snapshot.load(record,START)==null)throw new IllegalStateException("Original phone refresh policy was not captured.");
            // Only a match with the post-activation baseline permits returning to START.
            boolean returnToStart=before.samePolicy(Snapshot.load(record,NATIVE));
            store.update(p->{before.save(p,BEFORE);applied.save(p,APPLIED);p.setProperty(ACTIVE,"true");p.setProperty(PENDING,Boolean.toString(returnToStart));});
            try{
                platform.write(before,applied);
                if(!applied.samePolicy(platform.read(applied.physicalId)))throw new IllegalStateException("Android did not retain the 120 Hz policy.");
            }catch(Exception error){try{restore(false);}catch(Exception restoreError){log.accept("RefreshRate restore error "+restoreError.getClass().getSimpleName());}throw error;}
            log.accept("RefreshRate enabled rate=120 physical="+Long.toUnsignedString(applied.physicalId)+"; applied once; phone display timing stays active; screen-off uses the phone curtain");
            return "ON";
        }catch(Exception e){log.accept("RefreshRate error "+e.getClass().getSimpleName()+": "+String.valueOf(e.getMessage()).replace('|','/'));return "UNSUPPORTED";}
    }
    public synchronized boolean restore(boolean sessionEnding) throws Exception {
        Properties record=store.read();
        if(record==null||!needsRecovery(record))return true;
        boolean active=Boolean.parseBoolean(record.getProperty(ACTIVE));
        if(!active&&!sessionEnding)return true;
        boolean pending=Boolean.parseBoolean(record.getProperty(PENDING));
        Snapshot before=Snapshot.load(record,BEFORE);
        Snapshot expected=active?Snapshot.load(record,APPLIED):before;
        Snapshot saved=sessionEnding&&pending?Snapshot.load(record,START):before;
        if(expected==null||saved==null||before==null)throw new IllegalStateException("Refresh recovery snapshot is incomplete.");
        Snapshot current=platform.read(expected.physicalId);
        boolean owned=expected.samePolicy(current);
        if(owned){
            if(saved.physicalId!=expected.physicalId||saved.width!=expected.width||saved.height!=expected.height)saved=before;
            if(!saved.samePolicy(current))platform.write(expected,saved);
            if(!saved.samePolicy(platform.read(saved.physicalId)))throw new IllegalStateException("Original refresh policy was not restored.");
            log.accept("RefreshRate restored original phone policy");
        }else log.accept("RefreshRate released; Android or the user changed the policy");
        boolean finishLater=!sessionEnding&&owned&&pending;
        store.update(p->{p.setProperty(ACTIVE,"false");p.setProperty(PENDING,Boolean.toString(finishLater));});return true;
    }
}
