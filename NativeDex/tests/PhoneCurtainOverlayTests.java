import io.github.mazemei.dxmnativedex.PhoneCurtainOverlay;
import android.hardware.display.DisplayManagerGlobal;
import android.os.InputConfig;
import android.view.SurfaceControl;

public final class PhoneCurtainOverlayTests {
    private static final String TOKEN="0123456789abcdef0123456789abcdef";
    private static int checks;
    private static void check(boolean value,String label){if(!value)throw new AssertionError(label);checks++;System.out.println("PASS "+label);}
    public static void main(String[] args)throws Exception {
        SurfaceControl.reset();PhoneCurtainOverlay curtain=new PhoneCurtainOverlay(TOKEN);
        curtain.show();SurfaceControl s=SurfaceControl.last;
        check(curtain.diagnostic().contains("touchSinkSubmitted=true"),"the acknowledgement describes input submission only");
        check(curtain.isShown()&&s.visible&&s.colorLayer,"a curtain requires a committed color surface, not a Samsung enabled flag");
        check(s.alpha==1f&&s.color[0]==0f&&s.color[1]==0f&&s.color[2]==0f,"the requested curtain is fully opaque black");
        check(s.stack==0&&s.z==Integer.MAX_VALUE,"only the phone display0 layer stack is covered above normal windows");
        check(s.crop.right>=3120&&s.crop.bottom>=3120&&s.x==0&&s.y==0,"the cover includes both orientations and the complete phone surface");
        check(s.input.displayId==0&&s.input.replaceTouchableRegionWithCrop,"the phone-only touch sink follows the cover bounds");
        check((s.input.inputConfig&InputConfig.NO_INPUT_CHANNEL)!=0&&(s.input.inputConfig&InputConfig.NOT_FOCUSABLE)!=0,"covered touches do not pass through and keyboard focus is preserved");
        check(s.input.ownerPid==1234&&s.input.ownerUid==2000&&s.name.endsWith(TOKEN),"surface and input ownership belong to this shell session");
        for(int i=0;i<10;i++){curtain.show();curtain.refreshDisplay();}
        check(SurfaceControl.applications==1,"heartbeat and repeated hide never periodically reapply an unchanged surface");
        DisplayManagerGlobal.DISPLAY.layerStack=7;curtain.refreshDisplay();
        check(s.stack==7&&SurfaceControl.applications==2,"a changed primary phone layer stack moves only the owned cover");
        curtain.close();
        check(!curtain.isShown()&&!s.visible&&!s.valid&&SurfaceControl.releases==1,"show/disconnect removes and releases the owned surface");
        curtain.close();check(SurfaceControl.releases==1,"repeated cleanup never releases another surface");
        DisplayManagerGlobal.DISPLAY.layerStack=0;SurfaceControl.reset();SurfaceControl.failInput=true;
        curtain=new PhoneCurtainOverlay(TOKEN);try{curtain.show();}catch(Exception expected){}
        check(!curtain.isShown()&&!SurfaceControl.last.visible&&!SurfaceControl.last.valid,"a missing touch sink never creates a visible unprotected black cover");
        SurfaceControl.reset();SurfaceControl.failApply=true;curtain=new PhoneCurtainOverlay(TOKEN);
        try{curtain.show();}catch(Exception expected){}
        check(!curtain.isShown()&&!SurfaceControl.last.valid&&SurfaceControl.transactionsClosed==1,"a failed commit is cleaned and never reported as hidden");
        System.out.println("Phone curtain surface fixture checks passed: "+checks);
    }
}
