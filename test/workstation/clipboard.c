#include <windows.h>
#include <stdio.h>
#include <stdlib.h>
int main(int argc,char **argv) {
    int size=argc>1?atoi(argv[1]):64;
    HWND hwnd = CreateWindowA("STATIC","Clipboard fixture",0,0,0,1,1,NULL,NULL,NULL,NULL);
    if(!OpenClipboard(hwnd))return 1;
    EmptyClipboard();
    if(size) {
        HDC dc=GetDC(NULL);
        HBITMAP bm=CreateCompatibleBitmap(dc,size,size);
        HDC tmp=CreateCompatibleDC(dc);
        HGDIOBJ orig=SelectObject(tmp,bm);
        for(int i=0;i<5000;i++){
            RECT r={rand()%size,rand()%size,0,0};
            r.right=r.left+20;
            r.bottom=r.top+20;
            HBRUSH b=CreateSolidBrush(RGB(rand()%256,rand()%256,rand()%256));
            FillRect(tmp,&r,b);DeleteObject(b);
        }
        SelectObject(tmp,orig);
        DeleteDC(tmp); ReleaseDC(NULL,dc);
        if(!SetClipboardData(CF_BITMAP,bm))return 2;
    } else {
        HGLOBAL mem=GlobalAlloc(GHND,10);
        strcpy(GlobalLock(mem),"test");
        GlobalUnlock(mem); SetClipboardData(CF_TEXT,mem);
    }
    CloseClipboard();
    printf("fixture ready\n"); fflush(stdout);
    for(int t=0;t<350;t++){
        MSG m; while(PeekMessage(&m,NULL,0,0,PM_REMOVE)){TranslateMessage(&m);DispatchMessage(&m);}
        Sleep(100);
    }
    return 0;
}
