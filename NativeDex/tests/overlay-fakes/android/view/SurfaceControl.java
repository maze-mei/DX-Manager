package android.view;
import android.graphics.Rect;
public final class SurfaceControl {
    public static SurfaceControl last;
    public static int applications,releases,transactionsClosed;
    public static boolean failInput,failApply;
    public String name;
    public boolean valid=true,colorLayer,visible;
    public int stack,z;
    public float x,y,alpha;
    public float[] color;
    public Rect crop;
    public InputWindowHandle input;
    public boolean isValid(){return valid;}
    public void release(){if(valid)releases++;valid=false;visible=false;}
    public static void reset(){last=null;applications=releases=transactionsClosed=0;failInput=failApply=false;}
    public static final class Builder {
        private final SurfaceControl s=new SurfaceControl();
        public Builder setName(String n){s.name=n;return this;}
        public Builder setColorLayer(){s.colorLayer=true;return this;}
        public Builder setHidden(boolean value){s.visible=!value;return this;}
        public SurfaceControl build(){last=s;return s;}
    }
    public static final class Transaction {
        private SurfaceControl target;private boolean remove,show;
        public Transaction setLayerStack(SurfaceControl s,int stack){target=s;s.stack=stack;return this;}
        public Transaction setLayer(SurfaceControl s,int z){s.z=z;return this;}
        public Transaction setPosition(SurfaceControl s,float x,float y){s.x=x;s.y=y;return this;}
        public Transaction setCrop(SurfaceControl s,Rect r){s.crop=r;return this;}
        public Transaction setColor(SurfaceControl s,float[] c){s.color=c;return this;}
        public Transaction setAlpha(SurfaceControl s,float alpha){s.alpha=alpha;return this;}
        public Transaction setInputWindowInfo(SurfaceControl s,InputWindowHandle input){if(failInput)throw new IllegalStateException("input sink denied");s.input=input;return this;}
        public Transaction show(SurfaceControl s){target=s;show=true;return this;}
        public Transaction remove(SurfaceControl s){target=s;remove=true;return this;}
        public void apply(boolean synchronous){
            if(!synchronous)throw new AssertionError("Curtain was not synchronously committed");
            if(failApply){failApply=false;throw new IllegalStateException("transaction denied");}
            applications++;if(target!=null)target.visible=show&&!remove;
        }
        public void close(){transactionsClosed++;}
    }
}
