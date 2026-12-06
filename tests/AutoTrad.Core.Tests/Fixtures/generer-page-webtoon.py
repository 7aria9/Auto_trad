from PIL import Image, ImageDraw, ImageFont, ImageFilter
import random, math
random.seed(3)
W,H=720,2400
img=Image.new("RGB",(W,H),"white")
d=ImageDraw.Draw(img)
# panel 1: sky with white clouds, y 80..900
for y in range(80,900):
    t=(y-80)/820; d.line([(0,y),(W,y)],fill=(int(90+100*t),int(150+70*t),235))
for i in range(25):
    x,y=random.randint(0,W),random.randint(300,850); r=random.randint(30,90)
    d.ellipse([x-r,y-r//2,x+r,y+r//2],fill=(250,250,252))
# characters: dark shapes
d.rectangle([60,550,260,900],fill=(200,170,90)); d.ellipse([110,420,220,560],fill=(220,170,140))
d.rectangle([420,600,700,900],fill=(110,90,80))
# panel 2: 1000..1600 fiery
for y in range(1000,1700):
    d.line([(0,y),(W,y)],fill=(230,140+int(60*math.sin(y/9)),40))
for i in range(80):
    x=random.randint(0,W); d.line([(x,1000),(x+random.randint(-20,20),1700)],fill=(255,240,180),width=random.randint(1,4))
fontb=ImageFont.truetype("/usr/share/fonts/opentype/comic-neue/ComicNeue-Bold.otf",26)
def bubble(box,lines,outline=3,tail=None):
    if tail: d.polygon(tail,fill="white",outline="black")
    d.ellipse(box,fill="white",outline="black",width=outline)
    if tail: d.polygon([tail[0],tail[1],( (tail[0][0]+tail[1][0])/2, (tail[0][1]+tail[1][1])/2 - 3)],fill="white")
def text(box,lines):
    cx=(box[0]+box[2])/2; cy=(box[1]+box[3])/2; lh=30; y=cy-lh*len(lines)/2
    for l in lines:
        w=d.textlength(l,font=fontb); d.text((cx-w/2,y),l,fill="black",font=fontb); y+=lh
b1=(380,100,640,300)
bubble(b1,None,tail=[(470,290),(520,295),(500,340)]); text(b1,["THINGS LOOK","BAD FOR","ELDER ZHANG!"])
# two touching bubbles straddling the panel border into the white gutter
b2=(60,820,420,1060); b3=(300,880,700,1120)
d.ellipse(b2,fill="white",outline="black",width=2); d.ellipse(b3,fill="white",outline="black",width=2)
d.ellipse((b2[0]+2,b2[1]+2,b2[2]-2,b2[3]-2),fill="white")  # b2 drawn under b3? redraw b3 outline region
d.ellipse(b3,fill="white",outline="black",width=2)
text((60,820,330,1060),["YES... IF HE","CAN DODGE","LIKE THAT."]); text((360,880,700,1120),["NOBODY CAN","BEAT A","TRANSCENDENT!"])
b4=(380,1250,680,1480); bubble(b4,None); text(b4,["YOU'RE QUICK.","LET'S SEE HOW","LONG YOU LAST!"])
img=img.filter(ImageFilter.GaussianBlur(0.6))
img.save("/tmp/real/in/page.png") if False else None
import os; os.makedirs("/tmp/real/in",exist_ok=True); img.save("/tmp/real/in/page.png")
