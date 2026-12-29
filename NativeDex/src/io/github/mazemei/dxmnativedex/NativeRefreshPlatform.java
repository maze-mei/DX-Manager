package io.github.mazemei.dxmnativedex;

import android.os.IBinder;
import java.lang.reflect.Array;
import java.lang.reflect.Field;
import java.lang.reflect.Method;
import java.util.Properties;
import java.util.function.Consumer;

/** Hidden framework interfaces are discovered at runtime; all writes preserve physical resolution. */
public final class NativeRefreshPlatform implements NativeRefreshRate.Platform {
    private final Class<?> sc;
    public NativeRefreshPlatform() throws Exception {sc=Class.forName("android.view.SurfaceControl");}
    private static Object field(Object o,String name) throws Exception{return o.getClass().getField(name).get(o);}
    private static Object call(Class<?> c,String method,Class<?>[] types,Object... args) throws Exception {Method m=c.getDeclaredMethod(method,types);m.setAccessible(true);return m.invoke(null,args);}
    private IBinder token(long id) throws Exception {return (IBinder)call(sc,"getPhysicalDisplayToken",new Class<?>[]{long.class},id);}
    private Object specs(IBinder token) throws Exception {return call(sc,"getDesiredDisplayModeSpecs",new Class<?>[]{IBinder.class},token);}
    private Object dynamic(long id,IBinder token) throws Exception {try{return call(sc,"getDynamicDisplayInfo",new Class<?>[]{long.class},id);}catch(NoSuchMethodException older){return call(sc,"getDynamicDisplayInfo",new Class<?>[]{IBinder.class},token);}}
    private long primary() throws Exception {
        Class<?> global=Class.forName("android.hardware.display.DisplayManagerGlobal");Object instance=call(global,"getInstance",new Class<?>[0]);Object info=global.getMethod("getDisplayInfo",int.class).invoke(instance,0);
        Object address=field(info,"address");if(address!=null)try{Method getter=address.getClass().getMethod("getPhysicalDisplayId");getter.setAccessible(true);return ((Number)getter.invoke(address)).longValue();}catch(ReflectiveOperationException ignored){}
        IBinder binder=(IBinder)call(Class.forName("android.os.ServiceManager"),"getService",new Class<?>[]{String.class},"display");
        Object service=call(Class.forName("android.hardware.display.IDisplayManager$Stub"),"asInterface",new Class<?>[]{IBinder.class},binder);
        Method primary=service.getClass().getMethod("getPrimaryPhysicalDisplayId");primary.setAccessible(true);return ((Number)primary.invoke(service)).longValue();
    }
    public NativeRefreshRate.Snapshot read() throws Exception {return read(primary());}
    public long primaryPhysicalId() throws Exception { return primary(); }
    private static float peak(Object mode) throws Exception {try{return ((Number)field(mode,"peakRefreshRate")).floatValue();}catch(NoSuchFieldException old){return ((Number)field(mode,"refreshRate")).floatValue();}}
    public NativeRefreshRate.Snapshot read(long id) throws Exception {
        IBinder t=token(id);if(t==null)throw new IllegalStateException("Phone physical display is unavailable.");Object d=dynamic(id,t),s=specs(t);
        NativeRefreshRate.Snapshot result=new NativeRefreshRate.Snapshot();result.physicalId=id;int active=((Number)field(d,"activeDisplayModeId")).intValue();Object modes=field(d,"supportedDisplayModes"),current=null;
        for(int i=0;i<Array.getLength(modes);i++){Object mode=Array.get(modes,i);if(((Number)field(mode,"id")).intValue()==active)current=mode;}
        if(current==null)throw new IllegalStateException("Current physical mode is unavailable.");result.width=((Number)field(current,"width")).intValue();result.height=((Number)field(current,"height")).intValue();result.targetMode=active;
        for(int i=0;i<Array.getLength(modes);i++){Object m=Array.get(modes,i);if(((Number)field(m,"width")).intValue()==result.width&&((Number)field(m,"height")).intValue()==result.height&&peak(m)>=119.5f){result.targetMode=((Number)field(m,"id")).intValue();result.supported=true;if(result.targetMode==active)break;}}
        result.fields.put("defaultMode",String.valueOf(field(s,"defaultMode")));result.fields.put("allowGroupSwitching",String.valueOf(field(s,"allowGroupSwitching")));
        try{
            for(String group:new String[]{"primaryRanges","appRequestRanges"})for(String kind:new String[]{"physical","render"})for(String bound:new String[]{"min","max"})result.fields.put(group+"."+kind+"."+bound,String.valueOf(field(field(field(s,group),kind),bound)));
        }catch(NoSuchFieldException older){for(String key:new String[]{"primaryRefreshRateMin","primaryRefreshRateMax","appRequestRefreshRateMin","appRequestRefreshRateMax"})result.fields.put(key,String.valueOf(field(s,key)));}
        return result;
    }
    public void write(NativeRefreshRate.Snapshot expected,NativeRefreshRate.Snapshot value) throws Exception {
        NativeRefreshRate.Snapshot current=read(value.physicalId);if(current.width!=value.width||current.height!=value.height)throw new IllegalStateException("Phone resolution changed; refresh override was not written.");
        if(!expected.samePolicy(current))throw new IllegalStateException("Display policy changed before refresh write.");
        IBinder t=token(value.physicalId);Object s=specs(t);
        for(java.util.Map.Entry<String,String> entry:value.fields.entrySet()){
            String[] path=entry.getKey().split("\\.");Object owner=s;for(int i=0;i<path.length-1;i++)owner=field(owner,path[i]);Field f=owner.getClass().getField(path[path.length-1]);
            if(f.getType()==boolean.class)f.setBoolean(owner,Boolean.parseBoolean(entry.getValue()));else if(f.getType()==int.class)f.setInt(owner,Integer.parseInt(entry.getValue()));else f.setFloat(owner,Float.parseFloat(entry.getValue()));
        }
        for(Method m:sc.getDeclaredMethods())if(m.getName().equals("setDesiredDisplayModeSpecs")&&m.getParameterTypes().length==2){
            Object arg=s;if(m.getParameterTypes()[1].isArray()){arg=Array.newInstance(s.getClass(),1);Array.set(arg,0,s);}
            m.setAccessible(true);
            if(!expected.samePolicy(read(value.physicalId)))throw new IllegalStateException("Display policy changed during refresh write.");
            if(Boolean.FALSE.equals(m.invoke(null,t,arg)))throw new IllegalStateException("Android rejected the display policy.");return;
        }
        throw new NoSuchMethodException("setDesiredDisplayModeSpecs");
    }
    public static NativeRefreshRate create(String token,Consumer<String> log) throws Exception {
        return new NativeRefreshRate(new NativeRefreshPlatform(),new NativeRefreshRate.Store(){
            public Properties read() throws Exception {Properties p=NativeRecovery.read();if(p==null||!token.equals(p.getProperty("token")))throw new IllegalStateException("Native refresh token changed.");return p;}
            public void update(Consumer<Properties> mutation) throws Exception {NativeRecovery.updateRefresh(token,mutation);}
        },log);
    }
    public static boolean recover(String token) throws Exception {
        Properties p=NativeRecovery.read();if(p==null||!token.equals(p.getProperty("token"))||!NativeRefreshRate.needsRecovery(p))return true;
        return create(token,com.scrcpydex.server.Ln::i).restore(true);
    }
}
