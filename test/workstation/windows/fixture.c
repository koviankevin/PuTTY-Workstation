/* Test translation unit only. Image data always comes from synthetic in-memory fixtures. */
#define COBJMACROS
#include "putty.h"
static HWND qawnd;
static int format(void) {
    return (int)(INT_PTR)GetPropW(qawnd,L"WS_TEST_FORMAT");
}
static BOOL WINAPI qa_open(HWND h) { qawnd=h;return h!=NULL; }
static HGLOBAL png;
static HBITMAP bm;
static HANDLE qa_get(UINT f) {
    if (format()==1 && f==RegisterClipboardFormatW(L"PNG")) {
        if (!png) {
            FILE *fp=fopen("synthetic.png","rb");
            if(!fp)return NULL;
            fseek(fp,0,SEEK_END);long n=ftell(fp);rewind(fp);
            if(n<33 || n>2000000){fclose(fp);return NULL;}
            png=GlobalAlloc(GHND,n+8);void *buf=GlobalLock(png);
            fread(buf,1,n,fp);fclose(fp);GlobalUnlock(png);
        }
        return png;
    }
    if (format()==2 && f==CF_BITMAP) {
        if(!bm)bm=(HBITMAP)LoadImageW(NULL,L"synthetic.bmp",IMAGE_BITMAP,0,0,LR_LOADFROMFILE|LR_CREATEDIBSECTION);
        return bm;
    }
    return NULL;
}
#define OpenClipboard(h) qa_open(h)
#define GetClipboardData(f) qa_get(f)
#define IsClipboardFormatAvailable(f) (GetPropW(wgs->term_hwnd,L"WS_TEST_FORMAT")!=NULL)
#define CloseClipboard() ((void)0)
#include "../../../windows/workstation.c"
