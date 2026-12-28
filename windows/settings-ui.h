/* Workstation settings. Uses PuTTY's portable control descriptions, native
 * keyboard routing, validators, persistence and Apply/Cancel handlers. */
#define PREF_FIND 31001
#define PREF_LIST 31002
#define PREF_CLEAR 31003
#define PREF_NAV 246
#define PREF_BAR 68
#define PREF_INK RGB(231,238,249)
#define PREF_MUTED RGB(157,177,201)
#define PREF_MINT RGB(107,223,197)
#define PREF_BG RGB(18,26,38)
#define PREF_RAIL RGB(13,20,31)
#define PREF_FIELD RGB(29,41,58)
#define PREF_STROKE RGB(49,65,85)

typedef struct {
    const char *path;
    const wchar_t *title, *terms;
    int icon;
} PrefLabel;

static const PrefLabel pref_labels[] = {
    {"Session", L"\u9023\u7dda\u8207\u7ad9\u53f0", L"\u4e3b\u6a5f \u5e33\u865f \u9023\u63a5\u57e0 \u5de5\u4f5c\u968e\u6bb5 \u5132\u5b58 \u8f09\u5165 \u522a\u9664 \u901a\u8a0a\u5354\u5b9a host port site", 0xe839},
    {"Session/Workstation", L"\u526a\u8cbc\u7c3f\u8cbc\u5716", L"\u5716\u7247 \u8cbc\u4e0a \u526a\u8cbc\u7c3f SFTP", 0xe91b},
    {"Terminal/Keyboard", L"\u9375\u76e4", L"\u6309\u9375 \u5feb\u6377\u9375 \u65b9\u5411\u9375 \u8f38\u5165 Shift Ctrl Left Arrow Shift+Left Shift+\u65b9\u5411\u9375 Backspace", 0xe765},
    {"Window/Selection", L"\u6ed1\u9f20\u8207\u9078\u5b57", L"\u62d6\u66f3 \u53f3\u9375 \u9078\u53d6 \u53cd\u767d \u8907\u88fd \u8cbc\u4e0a \u526a\u8cbc\u7c3f \u6ed1\u9f20 mouse", 0xe962},
    {"Window/Appearance", L"\u5b57\u578b\u8207\u5916\u89c0", L"\u5b57\u9ad4 \u5b57\u7d1a \u6e38\u6a19 \u908a\u6846 \u5b57\u5f62 font dpi", 0xe8d2},
    {"Window/Colours", L"\u8272\u5f69", L"\u984f\u8272 \u914d\u8272 \u8272\u76e4 \u80cc\u666f \u524d\u666f \u8272\u5f69 \u4e3b\u984c colors", 0xe790},
    {"Connection/SSH/Auth/Credentials", L"\u79c1\u9470\u8207\u6191\u8b49", L"\u91d1\u9470 \u79c1\u9470 \u8a8d\u8b49 \u8b49\u66f8 PPK private key", 0xe8d7},
    {"Connection/SSH/Tunnels", L"\u9023\u63a5\u57e0\u8f49\u9001", L"\u901a\u9053 \u96a7\u9053 \u96d9\u5411 \u8f49\u767c \u672c\u6a5f \u9060\u7aef port forwarding tunnels", 0xe8ab},
    {"Session/Logging", L"\u8a18\u9304\u6a94", L"\u65e5\u8a8c \u7d00\u9304 \u8a18\u9304 \u6a94\u6848 log", 0xe8a5},
    {"Terminal", L"\u7d42\u7aef\u6a5f", L"\u6a21\u64ec \u56de\u986f \u63db\u884c \u884c\u70ba", 0xe756},
    {"Terminal/Bell", L"\u97ff\u9234\u8207\u901a\u77e5", L"\u97f3\u6548 \u63d0\u9192 \u8b66\u544a", 0xe7ed},
    {"Terminal/Features", L"\u7d42\u7aef\u6a5f\u529f\u80fd", L"\u529f\u80fd \u9650\u5236 \u529f\u80fd\u9375", 0xe713},
    {"Window", L"\u8996\u7a97\u8207\u6372\u52d5", L"\u6372\u8ef8 \u6efe\u8f2a \u884c\u6578 \u6b77\u53f2 \u5927\u5c0f", 0xe737},
    {"Window/Behaviour", L"\u8996\u7a97\u884c\u70ba", L"\u6a19\u984c \u6700\u5c0f\u5316 \u6700\u5927\u5316 \u5168\u87a2\u5e55", 0xe740},
    {"Window/Translation", L"\u6587\u5b57\u7de8\u78bc", L"\u5b57\u5143 \u4e2d\u6587 \u8a9e\u8a00 UTF-8 Big5 \u7de8\u78bc", 0xe774},
    {"Window/Selection/Copy", L"\u8907\u88fd\u683c\u5f0f", L"\u8907\u88fd \u8cbc\u4e0a \u9078\u5b57 \u526a\u8cbc\u7c3f clipboard", 0xe8c8},
    {"Connection", L"\u9023\u7dda\u7dad\u6301", L"\u5fc3\u8df3 \u4fdd\u6301 \u65b7\u7dda keepalive TCP", 0xe968},
    {"Connection/Data", L"\u767b\u5165\u8207\u74b0\u5883", L"\u5e33\u865f \u4f7f\u7528\u8005 \u540d\u7a31 \u81ea\u52d5 \u767b\u5165 \u74b0\u5883\u8b8a\u6578 username", 0xe77b},
    {"Connection/Proxy", L"\u4ee3\u7406\u4f3a\u670d\u5668", L"\u8df3\u677f \u4e3b\u6a5f \u4ee3\u7406 SOCKS HTTP proxy jump", 0xe774},
    {"Connection/SSH", L"SSH \u9023\u7dda", L"\u9060\u7aef\u6307\u4ee4 \u9023\u7dda \u5171\u7528 \u5354\u5b9a", 0xe72e},
    {"Connection/SSH/Auth", L"SSH \u9a57\u8b49", L"\u8a8d\u8b49 \u8f49\u9001 \u91d1\u9470 \u8eab\u5206 Pageant agent", 0xe73e},
    {"Connection/SSH/Host keys", L"\u4e3b\u6a5f\u91d1\u9470", L"\u6307\u7d0b \u6191\u8b49 \u4e3b\u6a5f \u91d1\u9470", 0xe72e},
    {"Connection/SSH/Kex", L"\u91d1\u9470\u4ea4\u63db", L"\u6f14\u7b97\u6cd5 \u91d1\u9470", 0xe8d7},
    {"Connection/SSH/Cipher", L"\u52a0\u5bc6\u6f14\u7b97\u6cd5", L"\u5bc6\u78bc \u52a0\u5bc6 \u6f14\u7b97\u6cd5", 0xe72e},
    {"Connection/SSH/Auth/GSSAPI", L"GSSAPI \u9a57\u8b49", L"\u9a57\u8b49 Kerberos", 0xe73e},
    {"Connection/SSH/TTY", L"\u9060\u7aef\u7d42\u7aef\u6a5f", L"\u9060\u7aef \u7d42\u7aef\u6a5f \u6a21\u5f0f", 0xe756},
    {"Connection/SSH/X11", L"X11 \u5716\u5f62\u8f49\u9001", L"\u8f49\u767c Linux \u8996\u7a97 gvim xming", 0xe7f4},
    {"Connection/SSH/Bugs", L"SSH \u76f8\u5bb9\u6027", L"\u4f3a\u670d\u5668 \u932f\u8aa4 \u76f8\u5bb9\u6027", 0xe90f},
    {"Connection/SSH/More bugs", L"\u5176\u4ed6\u76f8\u5bb9\u6027", L"\u4f3a\u670d\u5668 \u932f\u8aa4 \u76f8\u5bb9\u6027", 0xe90f},
    {"Connection/Serial", L"\u5e8f\u5217\u57e0", L"\u4e32\u5217\u57e0 \u5e8f\u5217 com baud", 0xe839},
    {"Connection/Telnet", L"Telnet", L"\u901a\u8a0a\u5354\u5b9a", 0xe839},
    {"Connection/Rlogin", L"Rlogin", L"\u901a\u8a0a\u5354\u5b9a", 0xe839},
    {"Connection/SUPDUP", L"SUPDUP", L"\u901a\u8a0a\u5354\u5b9a", 0xe839},
};

typedef struct {
    const PrefLabel *label;
    char *path;
    wchar_t fallback[128];
} PrefPage;

typedef struct PreferencesUI {
    HWND window, find, nav, clear;
    HFONT regular, medium, heading, footFont, glyph;
    HBRUSH paper, field, rail;
    int dpi, width, height, railwidth, selected, pending;
    PrefPage *pages;
    size_t count;
    bool changing;
} PreferencesUI;

static int pref_px(PreferencesUI *u, int value)
{
    return MulDiv(value, u->dpi, 96);
}

static const wchar_t *pref_title(PrefPage *page)
{
    return page->label ? page->label->title : page->fallback;
}

static HFONT pref_font(PreferencesUI *u, int pixels, int weight, bool icon)
{
    return CreateFontW(-pref_px(u,pixels),0,0,0,weight,0,0,0,DEFAULT_CHARSET,
        OUT_DEFAULT_PRECIS,CLIP_DEFAULT_PRECIS,CLEARTYPE_QUALITY,
        DEFAULT_PITCH,icon?L"Segoe MDL2 Assets":L"Microsoft JhengHei UI");
}

static void pref_fill(HDC dc,RECT r,COLORREF color,int radius)
{
    HBRUSH brush=CreateSolidBrush(color);
    if (radius) {
        HGDIOBJ old=SelectObject(dc,brush);
        HGDIOBJ pen=SelectObject(dc,GetStockObject(NULL_PEN));
        RoundRect(dc,r.left,r.top,r.right,r.bottom,radius,radius);
        SelectObject(dc,pen);
        SelectObject(dc,old);
    } else FillRect(dc,&r,brush);
    DeleteObject(brush);
}

static void pref_text(HDC dc, RECT r, HFONT font, COLORREF color,
                      const wchar_t *s, UINT align)
{
    HGDIOBJ prev=SelectObject(dc,font);
    SetBkMode(dc,TRANSPARENT);
    SetTextColor(dc,color);
    DrawTextW(dc,s,-1,&r,align|DT_SINGLELINE|DT_VCENTER|DT_END_ELLIPSIS|DT_NOPREFIX);
    SelectObject(dc,prev);
}

static void pref_add_page(PreferencesUI *u,char *path,const PrefLabel *label)
{
    PrefPage *p=&u->pages[u->count++];
    p->path=path;
    p->label=label;
    if (!label) {
        const char *name=strrchr(path,'/');
        MultiByteToWideChar(CP_ACP,0,name?name+1:path,-1,p->fallback,lenof(p->fallback));
    }
}

static const wchar_t *pref_findtext(const wchar_t *s,const wchar_t *q)
{
    size_t n=wcslen(q);
    for(;*s;s++)if(!_wcsnicmp(s,q,n))return s;
    return NULL;
}

static const wchar_t *pref_local(const wchar_t *s);

static bool pref_contains(const char *s,const wchar_t *needle)
{
    if (!s) return false;
    wchar_t buf[2048];
    if (!MultiByteToWideChar(CP_ACP,0,s,-1,buf,lenof(buf))) return false;
    return pref_findtext(buf,needle) || pref_findtext(pref_local(buf),needle);
}
static bool pref_matches(PortableDialogStuff *pd,PrefPage *page,const wchar_t *q)
{
    if (!*q || pref_contains(page->path,q) || pref_findtext(pref_title(page),q) ||
        (page->label && pref_findtext(page->label->terms,q))) return true;
    for(int i=-1;(i=ctrl_find_path(pd->ctrlbox,page->path,i))>=0;){
        struct controlset *s=pd->ctrlbox->ctrlsets[i];
        if(pref_contains(s->boxtitle,q))return true;
        for(size_t j=0;j<s->ncontrols;j++){
            dlgcontrol *c=s->ctrls[j];
            if(pref_contains(c->label,q))return true;
            if(c->type==CTRL_RADIO)
                for(int k=0;k<c->radio.nbuttons;k++)
                    if(pref_contains(c->radio.buttons[k],q))return true;
        }
    }
    return false;
}

static void pref_draw_nav(PreferencesUI *u,DRAWITEMSTRUCT *d)
{
    RECT r=d->rcItem;
    HDC dc=d->hDC;
    FillRect(dc,&r,u->rail);
    if(d->itemID==(UINT)-1 || d->itemData>=u->count)return;
    PrefPage *page=&u->pages[d->itemData];
    bool active=(d->itemState&ODS_SELECTED)!=0;
    int unit=pref_px(u,8);
    r.top+=1;r.bottom-=1;
    if(active)pref_fill(dc,r,RGB(27,60,64),pref_px(u,12));
    wchar_t glyph[2]={(wchar_t)(page->label?page->label->icon:0xe713),0};
    RECT icon=r;
    icon.left+=unit;icon.right=icon.left+unit*3;
    pref_text(dc,icon,u->glyph,active?PREF_MINT:PREF_MUTED,glyph,DT_CENTER);
    r.left+=unit*5;
    pref_text(dc,r,active?u->medium:u->regular,active?PREF_MINT:PREF_INK,pref_title(page),DT_LEFT);
    if((d->itemState&ODS_FOCUS)&&GetFocus()==u->nav){
        RECT focus=d->rcItem;InflateRect(&focus,-1,-1);DrawFocusRect(dc,&focus);
    }
}

static const wchar_t *pref_local(const wchar_t *s)
{
    static const struct {const wchar_t *src,*text;} table[]={
#include "settings-zh.h"
    };
    for(size_t i=0;i<lenof(table);i++)
        if(!wcscmp(s,table[i].src))return table[i].text;
    return s;
}

static void pref_caption(HWND h,wchar_t *s,int len)
{
    *s=0;
    GetWindowTextW(h,s,len);
    wchar_t *dest=s;
    for(wchar_t *p=s;*p;p++){
        if(*p==L'&'){
            if(p[1]!=L'&')continue;
            p++;
        }
        if(*p==L'\n'||*p==L'\r'||*p==L' '){
            if(dest!=s && dest[-1]!=L' ')*dest++=L' ';
        }else *dest++=*p;
    }
    if(dest>s&&dest[-1]==L' ')dest--;
    *dest=0;
}

/* Only replace the paint pass. All edit, radio and default-button behaviour
 * belongs to the system controls. Accessible names keep their accelerators. */
static LRESULT CALLBACK pref_control(HWND h, UINT msg, WPARAM wp, LPARAM lp)
{
    WNDPROC old=(WNDPROC)GetPropW(h,L"PW.NativeProc");
    PreferencesUI *u=(PreferencesUI *)GetPropW(GetParent(h),L"PW.Prefs");
    if(!old)return DefWindowProcW(h,msg,wp,lp);
    if(msg==WM_NCDESTROY){
        RemovePropW(h,L"PW.NativeProc");
        return CallWindowProcW(old,h,msg,wp,lp);
    }
    if(!u)return CallWindowProcW(old,h,msg,wp,lp);
    if(msg==WM_ERASEBKGND)return 1;
    if(msg==WM_MOUSEMOVE){
        TRACKMOUSEEVENT t={sizeof(t),TME_LEAVE,h,0};
        if(!GetPropW(h,L"PW.Hot")){
            SetPropW(h,L"PW.Hot",(HANDLE)1);
            TrackMouseEvent(&t);InvalidateRect(h,NULL,false);
        }
    }
    if(msg==WM_MOUSELEAVE){
        RemovePropW(h,L"PW.Hot");InvalidateRect(h,NULL,false);
    }
    if(msg!=WM_PAINT&&msg!=WM_PRINTCLIENT){
        LRESULT result=CallWindowProcW(old,h,msg,wp,lp);
        if(msg==BM_SETCHECK||msg==BM_SETSTATE||msg==BM_SETSTYLE||
           msg==WM_SETFOCUS||msg==WM_KILLFOCUS||msg==WM_SETTEXT||msg==WM_ENABLE||
           msg==CB_SETCURSEL||msg==CB_SHOWDROPDOWN||msg==WM_KEYUP||msg==WM_LBUTTONUP)
            InvalidateRect(h,NULL,false);
        return result;
    }
    PAINTSTRUCT ps;
    HDC dc=msg==WM_PAINT?BeginPaint(h,&ps):(HDC)wp;
    RECT r;GetClientRect(h,&r);
    wchar_t text[2048],cls[32];
    pref_caption(h,text,lenof(text));
    GetClassNameW(h,cls,lenof(cls));
    int type=GetWindowLongPtr(h,GWL_STYLE)&BS_TYPEMASK;
    bool focus=GetFocus()==h,hot=GetPropW(h,L"PW.Hot")!=NULL;
    COLORREF ink=IsWindowEnabled(h)?PREF_INK:RGB(109,128,148);
    int pad=pref_px(u,6);
    const wchar_t *label=pref_local(text);
    bool clear=GetDlgCtrlID(h)==PREF_CLEAR;
    if(!wcscmp(cls,L"ComboBox")){
        /* Keep the native drop-down list and selection handling. */
        FillRect(dc,&r,u->paper);
        pref_fill(dc,r,focus||hot?RGB(44,67,85):PREF_FIELD,pref_px(u,10));
        RECT arrow=r;
        arrow.left=r.right-pref_px(u,30);
        pref_text(dc,arrow,u->glyph,PREF_MUTED,L"\ue70d",DT_CENTER);
        r.right=arrow.left;r.left+=pref_px(u,10);
        pref_text(dc,r,u->regular,ink,label,DT_LEFT);
        if(focus)DrawFocusRect(dc,&r);
    }else if(!wcscmp(cls,L"Static")){
        FillRect(dc,&r,u->paper);
        COLORREF colour=IsWindowEnabled(h)?RGB(192,207,225):PREF_MUTED;
        HFONT font=u->regular;
        if((GetWindowLongPtr(h,GWL_STYLE)&SS_TYPEMASK)==SS_LEFTNOWORDWRAP && wcslen(label)>28)
            font=u->footFont;
        if(r.bottom>=pref_px(u,33)){
            HGDIOBJ orig=SelectObject(dc,font);
            SetBkMode(dc,TRANSPARENT);SetTextColor(dc,colour);
            DrawTextW(dc,label,-1,&r,DT_WORDBREAK|DT_NOPREFIX|DT_END_ELLIPSIS);
            SelectObject(dc,orig);
        }else pref_text(dc,r,font,colour,label,DT_LEFT);
    }else if(type==BS_GROUPBOX){
        RECT line=r;line.bottom=pref_px(u,24);
        FillRect(dc,&line,u->paper);
        if(*label){
            pref_text(dc,line,u->medium,PREF_MINT,label,DT_LEFT);
            SIZE sz;HGDIOBJ last=SelectObject(dc,u->medium);
            GetTextExtentPoint32W(dc,label,wcslen(label),&sz);SelectObject(dc,last);
            line.left=sz.cx+2*pad;line.top=line.bottom/2;line.bottom=line.top+1;
            if(line.left<line.right)pref_fill(dc,line,PREF_STROKE,0);
        }
    }else if(type==BS_RADIOBUTTON||type==BS_AUTORADIOBUTTON||
             type==BS_CHECKBOX||type==BS_AUTOCHECKBOX||type==BS_AUTO3STATE||type==BS_3STATE){
        FillRect(dc,&r,u->paper);
        bool radio=type==BS_RADIOBUTTON||type==BS_AUTORADIOBUTTON;
        int value=(int)SendMessage(h,BM_GETCHECK,0,0);
        RECT mark=r;
        mark.right=pref_px(u,18);
        wchar_t icon[2]={(wchar_t)(radio?(value?0xeccb:0xecca):
                      value==2?0xe73c:value?0xe73d:0xe739),0};
        pref_text(dc,mark,u->glyph,value||hot?PREF_MINT:PREF_MUTED,icon,DT_LEFT);
        r.left+=pref_px(u,22);
        pref_text(dc,r,u->regular,ink,label,DT_LEFT);
        if(focus)DrawFocusRect(dc,&r);
    }else{
        FillRect(dc,&r,clear?u->rail:u->paper);
        bool main=!wcscmp(text,L"Open")||!wcscmp(text,L"Apply");
        bool pressed=(SendMessage(h,BM_GETSTATE,0,0)&BST_PUSHED)!=0;
        COLORREF bg=main?(pressed?RGB(69,168,146):hot?RGB(123,235,202):PREF_MINT):
          pressed?RGB(46,76,94):hot?RGB(50,70,94):RGB(35,49,69);
        pref_fill(dc,r,bg,pref_px(u,12));
        pref_text(dc,r,u->medium,main?PREF_RAIL:!wcscmp(text,L"Delete")?RGB(255,164,156):ink,
                  clear?L"\u00d7":label,DT_CENTER);
        if(focus){InflateRect(&r,-3,-3);DrawFocusRect(dc,&r);}
    }
    if(msg==WM_PAINT)EndPaint(h,&ps);
    return 0;
}

static void pref_style(HWND h)
{
    if(GetPropW(h,L"PW.NativeProc"))return;
    WNDPROC old=(WNDPROC)GetWindowLongPtrW(h,GWLP_WNDPROC);
    if(old&&SetPropW(h,L"PW.NativeProc",(HANDLE)old))
        SetWindowLongPtrW(h,GWLP_WNDPROC,(LONG_PTR)pref_control);
}

static void pref_background(PreferencesUI *u,HDC dc)
{
    int width=u->width,height=u->height,left=u->railwidth;
    if(!u->paper||!u->nav)return;
    int pad=pref_px(u,24),bar=pref_px(u,PREF_BAR);
    RECT r={0,0,width,height};
    FillRect(dc,&r,u->paper);
    r.right=left;FillRect(dc,&r,u->rail);
    for(HWND field=GetWindow(u->window,GW_CHILD);field;field=GetWindow(field,GW_HWNDNEXT)){
        if(!GetPropW(field,L"PW.Field")||!(GetWindowLongPtr(field,GWL_STYLE)&WS_VISIBLE))continue;
        RECT b;
        GetWindowRect(field,&b);
        MapWindowPoints(NULL,u->window,(POINT *)&b,2);
        int gutter=pref_px(u,5);
        InflateRect(&b,pref_px(u,7),gutter);
        if(GetFocus()==field){
            pref_fill(dc,b,PREF_MINT,pref_px(u,11));
            InflateRect(&b,-1,-1);
        }
        pref_fill(dc,b,PREF_FIELD,pref_px(u,10));
    }
    RECT brand={pad,pref_px(u,15),left-pad,pref_px(u,53)};
    pref_text(dc,brand,u->heading,PREF_INK,L"PuTTY",DT_LEFT);
    brand.left+=pref_px(u,86);
    pref_text(dc,brand,u->footFont,PREF_MINT,L"\u8a2d\u5b9a\u4e2d\u5fc3",DT_LEFT);
    RECT footer={left+pad,height-bar,width-pad,height-bar+1};
    pref_fill(dc,footer,PREF_STROKE,0);
    if(u->selected>=0){
        PrefPage *page=&u->pages[u->selected];
        RECT title={left+pad,pref_px(u,14),width-pad,pref_px(u,53)};
        pref_text(dc,title,u->heading,PREF_INK,pref_title(page),DT_LEFT);
        wchar_t breadcrumb[180];
        MultiByteToWideChar(CP_ACP,0,page->path,-1,breadcrumb,lenof(breadcrumb));
        pref_text(dc,title,u->regular,PREF_MUTED,breadcrumb,DT_RIGHT);
        RECT line={left+pad,pref_px(u,62),width-pad,pref_px(u,62)+1};
        pref_fill(dc,line,PREF_STROKE,0);
    }
    int n=(int)SendMessage(u->nav,LB_GETCOUNT,0,0);
    wchar_t count[90];
    swprintf(count,lenof(count),L"%d \u9805\u5206\u985e     \u00b7     Ctrl + F \u641c\u5c0b",n);
    RECT status={pad,height-pref_px(u,48),left-pad,height-pref_px(u,9)};
    pref_text(dc,status,u->footFont,PREF_MUTED,n?count:L"\u6c92\u6709\u76f8\u7b26\u5206\u985e\uff0c\u8acb\u63db\u95dc\u9375\u5b57",DT_LEFT);
}

static void pref_layout(PortableDialogStuff *pd,int group)
{
    PreferencesUI *u=pd->prefs;
    HWND hwnd=u->window;
    RECT units={0,0,4,8};
    MapDialogRect(hwnd,&units);
    int bottom=u->height-pref_px(u,PREF_BAR+10);
    int top=pref_px(u,72);
    int height=bottom-top;
    struct winctrl *c;
    for(int i=0;(c=winctrl_findbyindex(&pd->ctrltrees[group],i))!=NULL;i++){
        for(int j=0;j<c->num_ids;j++){
            HWND child=GetDlgItem(hwnd,c->base_id+j);
            if(!child)continue;
            wchar_t cls[32];GetClassNameW(child,cls,lenof(cls));
            LONG_PTR style=GetWindowLongPtr(child,GWL_STYLE);
            bool button=!wcscmp(cls,L"Button"),label=!wcscmp(cls,L"Static");
            bool box=button&&(style&BS_TYPEMASK)==BS_GROUPBOX;
            if(label&&(style&SS_TYPEMASK)==SS_OWNERDRAW){ShowWindow(child,SW_HIDE);continue;}
            RECT rect;GetWindowRect(child,&rect);
            MapWindowPoints(NULL,hwnd,(POINT *)&rect,2);
            int x=rect.left,y=top+MulDiv(rect.top-15*units.bottom/8,height,206*units.bottom/8);
            int w=rect.right-rect.left,h=MulDiv(rect.bottom-rect.top,height,206*units.bottom/8);
            if(group==TREE_BASE){
                y=u->height-pref_px(u,52);
                h=pref_px(u,36);
            }
            if(button||label){
                if(box){
                    if(!GetWindowTextLengthW(child)){ShowWindow(child,SW_HIDE);continue;}
                    h=pref_px(u,24);
                    x=u->railwidth+pref_px(u,24);
                    w=u->width-x-pref_px(u,24);
                }
                if(button||(style&SS_TYPEMASK)==SS_LEFT||(style&SS_TYPEMASK)==SS_LEFTNOWORDWRAP)
                    pref_style(child);
            }
            if(!wcscmp(cls,L"Edit")||!wcscmp(cls,L"ListBox")){
                SetWindowLongPtr(child,GWL_EXSTYLE,GetWindowLongPtr(child,GWL_EXSTYLE)&~WS_EX_CLIENTEDGE);
                SetWindowLongPtr(child,GWL_STYLE,style&~WS_BORDER);
                if(!wcscmp(cls,L"Edit")){
                    if(!(style&ES_MULTILINE)&&w>=pref_px(u,46)){
                        int inner=pref_px(u,20);
                        x+=pref_px(u,7);w-=2*pref_px(u,7);
                        y+=(h-inner)/2;h=inner;
                        SetPropW(child,L"PW.Field",(HANDLE)1);
                    }
                }else if(group==TREE_PANEL && c->ctrl && c->ctrl->type==CTRL_LISTBOX &&
                         !strcmp(u->pages[u->pending].path,"Session")){
                    x+=pref_px(u,7);w-=2*pref_px(u,7);
                    y+=pref_px(u,5);h-=pref_px(u,10);
                    SetPropW(child,L"PW.Field",(HANDLE)1);
                }
            }
            if(!wcscmp(cls,L"ComboBox")){
                if((style & 3)==CBS_DROPDOWNLIST)
                    pref_style(child);
                RECT drop={0};SendMessage(child,CB_GETDROPPEDCONTROLRECT,0,(LPARAM)&drop);
                h=max(h,drop.bottom-drop.top);
            }
            SendMessage(child,WM_SETFONT,(WPARAM)u->regular,false);
            SetWindowPos(child,NULL,x,y,w,h,SWP_NOZORDER|SWP_NOACTIVATE|SWP_FRAMECHANGED);
        }
    }
}

static void pref_open(PortableDialogStuff *pd,int index)
{
    PreferencesUI *u=pd->prefs;
    if(index==u->selected||index<0||(size_t)index>=u->count||u->changing)return;
    u->changing=true;
    u->pending=index;
    HWND hwnd=u->window;
    pd->initialised=false;
    if(u->selected>=0)SendMessage(hwnd,WM_SETREDRAW,false,0);
    struct winctrl *c;
    while((c=winctrl_findbyindex(&pd->ctrltrees[TREE_PANEL],0))!=NULL){
        for(int j=0;j<c->num_ids;j++){
            HWND child=GetDlgItem(hwnd,c->base_id+j);
            if(child)DestroyWindow(child);
        }
        winctrl_rem_shortcuts(pd->dp,c);
        winctrl_remove(&pd->ctrltrees[TREE_PANEL],c);
        sfree(c->data);sfree(c);
    }
    RECT units={0,0,4,8};MapDialogRect(hwnd,&units);
    int border=MulDiv(pref_px(u,22),4,units.right)-3;
    pds_create_controls(pd,TREE_PANEL,IDCX_PANELBASE,
        MulDiv(u->railwidth,4,units.right)+border,border,0,u->pages[index].path);
    dlg_refresh(NULL,pd->dp);
    pref_layout(pd,TREE_PANEL);
    bool first=u->selected<0;
    u->selected=index;
    if(!first){
        pd->initialised=true;
        SendMessage(hwnd,WM_SETREDRAW,true,0);
        RedrawWindow(hwnd,NULL,NULL,RDW_INVALIDATE|RDW_ERASE|RDW_ALLCHILDREN);
    }
    u->changing=false;
}

static void pref_filter(PortableDialogStuff *pd)
{
    PreferencesUI *u=pd->prefs;
    wchar_t text[100];
    GetWindowTextW(u->find,text,lenof(text));
    int selected=-1;
    SendMessage(u->nav,WM_SETREDRAW,false,0);
    SendMessage(u->nav,LB_RESETCONTENT,0,0);
    for(size_t i=0;i<u->count;i++){
        PrefPage *page=&u->pages[i];
        if(!pref_matches(pd,page,text))continue;
        int row=(int)SendMessageW(u->nav,LB_ADDSTRING,0,(LPARAM)pref_title(page));
        if(row<0)continue;
        SendMessage(u->nav,LB_SETITEMDATA,row,(LPARAM)i);
        if(i==(size_t)u->selected)selected=row;
    }
    if((*text||selected<0)&&SendMessage(u->nav,LB_GETCOUNT,0,0)>0)selected=0;
    SendMessage(u->nav,LB_SETCURSEL,selected,0);
    SendMessage(u->nav,WM_SETREDRAW,true,0);
    InvalidateRect(u->nav,NULL,true);
    InvalidateRect(u->window,NULL,true);
    if(selected>=0)pref_open(pd,(int)SendMessage(u->nav,LB_GETITEMDATA,selected,0));
}

static void pref_free(PreferencesUI *u)
{
    if(!u)return;
    DeleteObject(u->regular);DeleteObject(u->medium);DeleteObject(u->heading);
    DeleteObject(u->footFont);DeleteObject(u->glyph);
    DeleteObject(u->paper);DeleteObject(u->field);DeleteObject(u->rail);
    sfree(u->pages);sfree(u);
}

static void pref_init(PortableDialogStuff *pd,HWND hwnd)
{
    PreferencesUI *u=pd->prefs=snew(PreferencesUI);
    memset(u,0,sizeof(*u));
    u->window=hwnd;u->selected=-1;
    SetPropW(hwnd,L"PW.Prefs",u);
    pds_initdialog_start(pd,hwnd);
    HDC dc=GetDC(hwnd);u->dpi=GetDeviceCaps(dc,LOGPIXELSY);ReleaseDC(hwnd,dc);
    u->regular=pref_font(u,14,FW_NORMAL,false);
    u->medium=pref_font(u,14,FW_BOLD,false);
    u->footFont=pref_font(u,12,FW_NORMAL,false);
    u->heading=pref_font(u,23,FW_BOLD,false);
    u->glyph=pref_font(u,15,FW_NORMAL,true);
    u->paper=CreateSolidBrush(PREF_BG);u->rail=CreateSolidBrush(PREF_RAIL);u->field=CreateSolidBrush(PREF_FIELD);
    RECT work,outer,client;
    SystemParametersInfo(SPI_GETWORKAREA,0,&work,0);
    GetWindowRect(hwnd,&outer);GetClientRect(hwnd,&client);
    int framew=outer.right-outer.left-client.right,frameh=outer.bottom-outer.top-client.bottom;
    u->width=min(pref_px(u,980),work.right-work.left-framew-pref_px(u,20));
    u->height=min(pref_px(u,692),work.bottom-work.top-frameh-pref_px(u,12));
    u->railwidth=pref_px(u,PREF_NAV);
    SetWindowPos(hwnd,NULL,0,0,u->width+framew,u->height+frameh,SWP_NOMOVE|SWP_NOZORDER|SWP_NOACTIVATE);
    centre_window(hwnd);
    SendMessage(hwnd,WM_SETICON,ICON_BIG,(LPARAM)LoadIcon(hinst,MAKEINTRESOURCE(IDI_CFGICON)));
    SetWindowTextW(hwnd,L"PuTTY Workstation    \u00b7    \u5b8c\u6574\u8a2d\u5b9a");
    int pad=pref_px(u,16);
    RECT units={0,0,4,8};MapDialogRect(hwnd,&units);
    pds_create_controls(pd,TREE_BASE,IDCX_STDBASE,
        MulDiv(u->railwidth+pref_px(u,20),4,units.right),MulDiv(pref_px(u,20),4,units.right),0,"");
    pref_layout(pd,TREE_BASE);
    u->pages=snewn(pd->ctrlbox->nctrlsets,PrefPage);
    for(size_t i=0;i<lenof(pref_labels);i++){
        int n=ctrl_find_path(pd->ctrlbox,pref_labels[i].path,-1);
        if(n>=0)pref_add_page(u,pd->ctrlbox->ctrlsets[n]->pathname,&pref_labels[i]);
    }
    /* Any future backend pages are accessible without a translation entry. */
    for(size_t i=0;i<pd->ctrlbox->nctrlsets;i++){
        char *path=pd->ctrlbox->ctrlsets[i]->pathname;
        if(!*path)continue;
        size_t j=0;
        for(;j<u->count;j++)if(!strcmp(path,u->pages[j].path))break;
        if(j==u->count)pref_add_page(u,path,NULL);
    }
    u->find=CreateWindowExW(0,L"Edit",L"",WS_VISIBLE|WS_CHILD|WS_TABSTOP|ES_AUTOHSCROLL,
        pad+pref_px(u,7),pref_px(u,68),u->railwidth-2*pad-pref_px(u,48),pref_px(u,20),
        hwnd,(HMENU)PREF_FIND,hinst,NULL);
    SendMessage(u->find,WM_SETFONT,(WPARAM)u->regular,false);
    SendMessage(u->find,EM_SETLIMITTEXT,96,0);
    SetPropW(u->find,L"PW.Field",(HANDLE)1);
    SendMessageW(u->find,0x1501,1,(LPARAM)L"\u641c\u5c0b\u8a2d\u5b9a");
    u->clear=CreateWindowExW(0,L"Button",L"\u6e05\u9664\u641c\u5c0b",WS_VISIBLE|WS_CHILD|WS_TABSTOP|BS_PUSHBUTTON,
        u->railwidth-pad-pref_px(u,28),pref_px(u,64),pref_px(u,28),pref_px(u,28),
        hwnd,(HMENU)PREF_CLEAR,hinst,NULL);
    pref_style(u->clear);
    u->nav=CreateWindowExW(0,L"ListBox",L"",WS_VISIBLE|WS_CHILD|WS_TABSTOP|WS_VSCROLL|
        LBS_NOTIFY|LBS_OWNERDRAWFIXED|LBS_HASSTRINGS|LBS_NOINTEGRALHEIGHT,
        pad,pref_px(u,110),u->railwidth-2*pad,u->height-pref_px(u,164),
        hwnd,(HMENU)PREF_LIST,hinst,NULL);
    SendMessage(u->nav,LB_SETITEMHEIGHT,0,pref_px(u,37));
    SetPropW(hwnd,L"PW.Find",u->find);
    SetPropW(hwnd,L"PW.Navigation",u->nav);
    pref_filter(pd);
    pds_initdialog_finish(pd);
}

static INT_PTR pref_dialog(PortableDialogStuff *pd,HWND hwnd,UINT msg,WPARAM wp,LPARAM lp)
{
    PreferencesUI *u=pd->prefs;
    switch(msg){
      case WM_PRINTCLIENT:
      case WM_ERASEBKGND:
        if(u->nav)pref_background(u,(HDC)wp);
        return true;
      case WM_CTLCOLORDLG:
        return (INT_PTR)u->paper;
      case WM_CTLCOLOREDIT:
      case WM_CTLCOLORLISTBOX:
      case WM_CTLCOLORSTATIC:
      case WM_CTLCOLORBTN:{
        HDC dc=(HDC)wp;
        bool nav=(HWND)lp==u->nav;
        bool field=msg==WM_CTLCOLOREDIT||msg==WM_CTLCOLORLISTBOX;
        SetTextColor(dc,IsWindowEnabled((HWND)lp)?PREF_INK:PREF_MUTED);
        SetBkColor(dc,nav?PREF_RAIL:field?PREF_FIELD:PREF_BG);
        return (INT_PTR)(nav?u->rail:field?u->field:u->paper);
      }
      case WM_DRAWITEM:
        if(wp==PREF_LIST){pref_draw_nav(u,(DRAWITEMSTRUCT *)lp);return true;}
        break;
      case WM_COMMAND:
        if(lp&&(HIWORD(wp)==EN_SETFOCUS||HIWORD(wp)==EN_KILLFOCUS||
           HIWORD(wp)==LBN_SETFOCUS||HIWORD(wp)==LBN_KILLFOCUS)&&
           GetPropW((HWND)lp,L"PW.Field")){
            RECT b;
            GetWindowRect((HWND)lp,&b);
            MapWindowPoints(NULL,hwnd,(POINT *)&b,2);
            InflateRect(&b,pref_px(u,7),pref_px(u,5));
            InvalidateRect(hwnd,&b,true);
        }
        if(lp&&(HIWORD(wp)==CBN_SELCHANGE||HIWORD(wp)==CBN_CLOSEUP))
            InvalidateRect((HWND)lp,NULL,false);
        if(LOWORD(wp)==PREF_LIST){
            if(HIWORD(wp)==LBN_SELCHANGE){
                int row=(int)SendMessage(u->nav,LB_GETCURSEL,0,0);
                if(row>=0)pref_open(pd,(int)SendMessage(u->nav,LB_GETITEMDATA,row,0));
            }
            return true;
        }
        if(LOWORD(wp)==PREF_FIND){
            if(HIWORD(wp)==EN_CHANGE&&pd->initialised)pref_filter(pd);
            return true;
        }
        if(LOWORD(wp)==PREF_CLEAR){
            if(HIWORD(wp)==BN_CLICKED){
                SetWindowTextW(u->find,L"");SetFocus(u->find);
            }
            return true;
        }
        break;
      case WM_DESTROY:
        RemovePropW(hwnd,L"PW.Find");
        RemovePropW(hwnd,L"PW.Navigation");
        break;
      case WM_NCDESTROY:
        RemovePropW(hwnd,L"PW.Prefs");
        break;
    }
    return pds_default_dlgproc(pd,hwnd,msg,wp,lp);
}
