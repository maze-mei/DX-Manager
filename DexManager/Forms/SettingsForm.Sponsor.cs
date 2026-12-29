using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using DexManager.Services;
using DexManager.Utils;

namespace DexManager.Forms
{
    public sealed partial class SettingsForm
    {
        private void BuildSponsorPage(FlowLayoutPanel page)
        {
            page.Controls.Add(new UiLabel {
                Text=StoreUiText.Get("SponsorHeading.Text"), Font=UiFonts.Pixels(20,true),
                AutoSize=true, Tag="primary", Margin=new Padding(0,0,0,12)
            });
            var card=new RoundedPanel { Radius=20, Width=CardWidth, Height=280, Margin=Padding.Empty };
            var lines=new UiLabel[4];
            var keys=new[]{"SponsorLine.Text","SponsorInvite.Text","SponsorDetails.Text","SponsorThanks.Text"};
            for(int i=0;i<lines.Length;i++)
            {
                lines[i]=new UiLabel {Text=StoreUiText.Get(keys[i]),Font=UiFonts.Pixels(i==0?18:14,i==0),
                    AutoSize=false, Tag=i==0?"diagnostic-title":"primary",BackColor=Color.Transparent};
                card.Controls.Add(lines[i]);
            }
            var links=new SponsorButton[] {
                new SponsorButton(0,"Buy Me a Coffee","https://buymeacoffee.com/dxmanagerso","#FFDD00","#201B0D"),
                new SponsorButton(1,"PayPal","https://paypal.me/hyunhokang1000","#003087","#FFFFFF"),
                new SponsorButton(2,"GitHub Sponsors","https://github.com/sponsors/maze-mei","#FFE1EF","#942456")
            };
            var tips=new ToolTip();
            card.Disposed+=delegate {tips.Dispose();};
            foreach(var link in links) {card.Controls.Add(link);tips.SetToolTip(link,link.Address);}
            Action layout=delegate {
                float scale=Math.Max(1f,CurrentAutoScaleDimensions.Width/96f);
                int pad=(int)(24*scale), gap=(int)(12*scale), y=(int)(28*scale);
                int width=Math.Max(1,card.ClientSize.Width-2*pad);
                for(int i=0;i<lines.Length;i++)
                {
                    if(i==3)
                    {
                        y+=gap;
                        int w=Math.Max(1,(width-2*gap)/3), h=(int)(54*scale);
                        int x=(card.ClientSize.Width-3*w-2*gap)/2;
                        foreach(var link in links) {link.SetBounds(x,y,w,h); x+=w+gap;}
                        y+=h+2*gap;
                    }
                    var label=lines[i];
                    int height=TextRenderer.MeasureText(label.Text,label.Font,new Size(width,0),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height+(int)(5*scale);
                    label.SetBounds(pad,y,width,height);
                    y+=height+gap;
                }
                card.Height=y+pad-gap;
            };
            card.SizeChanged+=delegate {layout();};
            page.Controls.Add(card);
            layout();
        }
    }

    internal sealed class SponsorButton : Button
    {
        private readonly int index;
        private readonly Color fill,ink;
        internal readonly string Address;
        private bool hovered;
        public SponsorButton(int id,string name,string url,string background,string text)
        {
            index=id;Text=AccessibleName=name;Address=url;
            fill=ColorTranslator.FromHtml(background);ink=ColorTranslator.FromHtml(text);
            Cursor=Cursors.Hand;Font=UiFonts.Pixels(14,true);
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw,true);
        }
        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            try { Process.Start(new ProcessStartInfo(Address){UseShellExecute=true}); }
            catch(Exception) { MessageBox.Show(FindForm(),StoreUiText.Get("SponsorFailed")+Environment.NewLine+Address); }
        }
        protected override void OnMouseEnter(EventArgs e) {base.OnMouseEnter(e);hovered=true;Invalidate();}
        protected override void OnMouseLeave(EventArgs e) {base.OnMouseLeave(e);hovered=false;Invalidate();}
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            DesktopSurface.PaintBehind(g,this);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            int size=(int)Math.Round(20*g.DpiX/96f),gap=(int)Math.Round(9*g.DpiX/96f);
            using(var shape=DesktopSurface.RoundedPath(new Rectangle(0,0,Width-1,Height-1),gap))
            using(var brush=new SolidBrush(hovered?ControlPaint.Light(fill,0.12f):fill))g.FillPath(brush,shape);
            var flags=TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix;
            int w=TextRenderer.MeasureText(g,Text,Font,Size.Empty,flags).Width;
            int x=Math.Max(2,(Width-size-gap-w)/2);
            DrawMark(g,index,new Rectangle(x,(Height-size)/2,size,size),ink);
            TextRenderer.DrawText(g,Text,Font,new Rectangle(x+size+gap,0,Width-x-size-gap,Height),ink,flags);
            if(Focused && ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-5,-5),ink,fill);
        }
        internal static void DrawMark(Graphics g,int id,Rectangle bounds,Color color)
        {
            var saved=g.Save();
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TranslateTransform(bounds.X,bounds.Y);
            g.ScaleTransform(bounds.Width/2400f,bounds.Height/2400f);
            using(var path=new GraphicsPath(FillMode.Winding))
            using(var brush=new SolidBrush(color))
            {
                foreach(var data in Contours[id])
                {
                    var points=new Point[data.Length/2];
                    for(int j=0;j<points.Length;j++)points[j]=new Point(data[j*2],data[j*2+1]);
                    if(points.Length>=3)path.AddPolygon(points);
                }
                g.FillPath(brush,path);
            }
            g.Restore(saved);
        }
        // Simple Icons 13.21.0, CC0. SVG contours flattened at 0.035 units, scaled by 100.
        // https://github.com/simple-icons/simple-icons/tree/13.21.0/icons
        private static readonly short[][][] Contours=new short[][][] {
new short[][] {new short[] {2022,641,2008,575,1996,531,1977,492,1948,459,1908,437,1878,428,1851,413,1835,387,1828,356,1809,242,1800,192,1784,144,1766,117,1742,95,1684,65,1622,46,1546,29,1469,17,1314,4,1129,0,944,10,805,26,736,40,669,60,622,80,580,110,562,136,552,165,552,195,563,225,593,259,632,283,687,304,744,319,825,335,908,345,1073,356,1255,357,1438,345,1527,333,1551,322,1568,301,1577,275,1575,249,1562,225,1543,209,1519,202,1491,202,1421,211,1353,217,1176,223,1000,217,884,207,858,203,786,190,777,179,786,169,786,169,870,154,870,154,910,149,1081,137,1252,137,1454,152,1477,155,1556,169,1587,175,1618,183,1645,198,1664,223,1675,266,1707,415,1703,433,1687,443,1686,443,1675,445,1438,467,1201,474,965,467,731,444,689,438,592,422,534,420,507,426,480,438,441,468,412,508,396,557,385,608,375,660,371,687,372,714,386,767,415,812,457,845,509,864,791,904,1075,923,1359,923,1643,901,1664,904,1683,915,1694,933,1697,954,1690,1024,1588,2015,1583,2077,1575,2139,1561,2182,1535,2216,1500,2240,1457,2256,1370,2271,1281,2276,1085,2274,1030,2272,974,2265,921,2247,875,2216,847,2177,830,2132,820,2084,815,2037,742,1335,710,1026,703,1000,689,978,668,963,642,958,616,964,594,978,578,1000,574,1026,597,1244,692,2156,701,2203,718,2245,742,2281,772,2312,807,2337,846,2358,936,2383,1049,2395,1162,2399,1307,2400,1380,2396,1451,2386,1502,2373,1549,2354,1592,2329,1629,2298,1661,2262,1685,2220,1703,2173,1713,2121,1815,1121,1837,912,1849,885,1876,870,1934,852,1960,838,1983,818,2011,779,2025,735,2029,689,2022,641,2022,641},
new short[] {1874,719,1848,734,1816,742,1634,765,1452,781,1268,789,1085,788,824,770,564,738,539,733,518,720,507,699,504,672,507,645,512,621,526,580,539,564,558,556,596,556,635,562,711,578,885,599,1071,611,1259,613,1446,605,1632,585,1766,564,1797,559,1826,556,1853,563,1874,585,1884,608,1890,632,1891,682,1886,702,1874,719,1874,719},
new short[] {1258,1109,1191,1137,1118,1162,1037,1180,947,1188,868,1182,790,1166,878,2066,883,2095,893,2121,926,2164,972,2194,999,2201,1028,2204,1033,2204,1048,2205,1069,2206,1095,2207,1150,2210,1175,2210,1194,2211,1214,2210,1240,2210,1300,2207,1327,2206,1351,2205,1366,2204,1372,2204,1401,2201,1428,2194,1474,2164,1507,2121,1517,2095,1522,2066,1616,1071,1551,1054,1484,1047,1425,1052,1369,1066,1314,1085,1258,1109,1258,1109}},
new short[][] {new short[] {702,1920,282,1920,258,1915,239,1900,228,1879,226,1855,509,58,517,35,533,17,553,4,578,0,1300,0,1363,3,1423,11,1481,25,1536,44,1636,95,1722,162,1792,244,1844,337,1862,387,1875,440,1883,494,1884,550,1878,625,1865,686,1848,744,1798,854,1731,952,1649,1036,1553,1105,1446,1156,1389,1175,1330,1189,1269,1197,1207,1200,874,1200,850,1204,829,1217,814,1235,806,1258,774,1464,772,1472,703,1911,702,1920,702,1920},
new short[] {1979,614,1977,640,1963,710,1943,778,1917,842,1886,904,1809,1016,1715,1113,1604,1192,1544,1224,1482,1251,1416,1272,1348,1288,1279,1297,1207,1300,901,1300,872,1480,871,1488,802,1927,789,2011,787,2020,686,2020,636,2335,638,2359,649,2380,668,2395,692,2400,1053,2400,1077,2396,1098,2383,1113,2365,1121,2342,1216,1738,1225,1715,1240,1697,1261,1684,1285,1680,1497,1680,1560,1677,1620,1669,1679,1655,1736,1637,1843,1585,1939,1516,2022,1432,2089,1334,2138,1224,2156,1166,2168,1105,2175,1032,2172,962,2159,895,2138,830,2110,769,2073,712,2029,661,1979,614,1979,614}},
new short[][] {new short[] {1762,150,1677,155,1595,172,1516,198,1442,233,1373,277,1309,328,1251,387,1200,453,1149,387,1091,328,1027,277,958,233,884,198,805,172,723,155,638,150,577,153,517,163,458,178,401,199,346,226,293,258,197,338,116,436,82,491,54,551,31,614,14,681,4,751,0,825,4,904,14,982,30,1058,52,1132,112,1274,188,1407,277,1532,375,1648,479,1753,583,1848,716,1955,854,2056,997,2149,1144,2235,1147,2237,1148,2237,1148,2238,1173,2247,1200,2250,1227,2247,1252,2238,1252,2237,1253,2237,1256,2235,1403,2149,1546,2056,1684,1955,1817,1848,1921,1753,2025,1648,2123,1532,2212,1407,2288,1274,2348,1132,2370,1058,2386,982,2396,904,2400,825,2396,751,2386,681,2369,614,2346,551,2318,491,2284,436,2203,338,2107,258,2054,226,1999,199,1942,178,1883,163,1823,153,1762,150,1762,150},
new short[] {1671,1677,1559,1768,1443,1854,1324,1934,1200,2009,1200,2009,1199,2009,1076,1934,957,1854,841,1768,729,1677,631,1588,537,1492,452,1391,376,1286,314,1176,266,1062,235,945,227,885,224,825,234,727,261,639,302,562,356,497,418,445,488,407,562,383,637,375,713,382,786,402,855,434,918,477,974,530,1023,593,1062,664,1091,743,1108,777,1133,802,1164,818,1200,823,1236,818,1267,802,1292,777,1309,743,1338,664,1377,593,1426,530,1482,477,1545,434,1614,402,1687,382,1763,375,1838,383,1912,407,1981,445,2044,497,2098,562,2139,639,2166,727,2175,825,2173,885,2165,945,2134,1062,2086,1176,2023,1286,1948,1391,1862,1492,1769,1588,1671,1677,1671,1677}}

        };
    }
}
