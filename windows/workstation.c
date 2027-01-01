/* Image capture is only entered on an explicit Ctrl+V in the terminal.
 * The clipboard is closed before any network operation or user prompt. */
#define COBJMACROS
#include "putty.h"
#include "ssh.h"
#include "terminal.h"
#include "win-gui-seat.h"
#include "workstation.h"
#include <wincodec.h>

/* The WPF host supplies a pair of anonymous pipes only for embedded tabs.
 * One request at a time: op, two big-endian lengths, remote path, body.
 * Replies contain status, length and data. Local paths stay in the UI. */
typedef struct FileBridge {
    WinGuiSeat *seat;
    strbuf *request;
    struct handle *out;
    void *continuation;
    bool busy, broken;
} FileBridge;

static void files_sent(struct handle *h, size_t backlog, int err, bool close)
{
    FileBridge *b = handle_get_privdata(h);
    if (err || close)
        b->broken = true;
}

static void file_result(void *ctx, unsigned status, ptrlen body, void *continuation)
{
    FileBridge *b = ctx;
    b->continuation = continuation;
    /* A paused transfer can time out or disconnect while the client is
     * writing to disk. Do not put an unsolicited reply on the pipe. */
    if (!b->busy)
        return;
    b->busy = false;
    if (b->broken)
        return;
    unsigned char header[5];
    header[0] = status;
    PUT_32BIT_MSB_FIRST(header + 1, body.len);
    handle_write(b->out, header, sizeof(header));
    if (body.len)
        handle_write(b->out, body.ptr, body.len);
}

static size_t files_input(struct handle *h, const void *data, size_t len, int err)
{
    FileBridge *b = handle_get_privdata(h);
    if (err || !len || b->broken || b->busy) {
        b->broken = true;
        /* An embedded tab has no independent UI after its WPF owner
         * exits. Do not leave its SSH transport or retry timer alive. */
        if ((err || !len) && GetEnvironmentVariableA("PW_EMBEDDED", NULL, 0))
            PostQuitMessage(0);
        return 0;
    }
    strbuf *r = b->request;
    put_data(r, data, len);
    if (r->len < 9)
        return 0;
    size_t path = GET_32BIT_MSB_FIRST(r->u + 1);
    size_t size = GET_32BIT_MSB_FIRST(r->u + 5);
    if (path > 4096 || size > WS_FRAME_BYTES || r->len > 9 + path + size) {
        b->busy = true;
        file_result(b, WS_FAILED, make_ptrlen(NULL, 0), NULL);
        b->broken = true;
        return 0;
    }
    if (r->len < 9 + path + size)
        return 0;
    b->busy = true;
    WinGuiSeat *wgs = b->seat;
    int logging = conf_get_int(wgs->conf, CONF_logtype);
    bool disabled = wgs->session_closed || logging == LGTYP_PACKETS ||
        logging == LGTYP_SSHRAW;
    unsigned op = r->u[0];
    ptrlen body = make_ptrlen(r->u+9+path, size);
    if (b->continuation) {
        void *stream = b->continuation;
        b->continuation = NULL;
        file_channel_resume(stream, body, disabled || op != WS_NEXT || path != 0);
    } else if (op == WS_NEXT || op == WS_ABORT) {
        file_result(b, WS_FAILED, make_ptrlen(NULL, 0), NULL);
    } else if (op == WS_RETURN && !disabled && wgs->ws_started &&
               GetEnvironmentVariableA("PW_REMEMBER", NULL, 0) &&
               size < sizeof(wgs->ws_return)) {
        memcpy(wgs->ws_return, body.ptr, size);
        wgs->ws_return[size] = '\0';
        file_result(b, WS_OK, make_ptrlen(NULL,0), NULL);
    } else if (op == WS_FORWARD && !disabled) {
        int rc = ssh_workspace_forward(wgs->backend, make_ptrlen(r->u+9,path), body);
        unsigned char state = (unsigned char)rc;
        file_result(b, rc < 0 ? WS_FAILED : WS_OK, make_ptrlen(&state,1), NULL);
    } else if (op == WS_NEXT_KEY && !disabled) {
        wgs->ws_next_key = true;
        file_result(b, WS_OK, make_ptrlen(NULL,0), NULL);
    } else if (op == WS_RECORD && !disabled && size == 1) {
        Terminal *t = wgs->term;
        term_ws_record(t, *(const unsigned char *)body.ptr == '1');
        file_result(b, WS_OK, make_ptrlen(NULL,0), NULL);
    } else if (op == WS_CONTEXT && !disabled) {
        Terminal *t = wgs->term;
        strbuf *data = strbuf_new_nm();
        put_stringz(data, t->workstation_cwd);
        while (t->ws_count) {
            unsigned i = (t->ws_head + WS_RECORD_LIMIT - t->ws_count--)
                % WS_RECORD_LIMIT;
            put_stringz(data, t->ws_blocks[i].meta);
            put_string(data, t->ws_blocks[i].data,
                       sizeof(wchar_t) * t->ws_blocks[i].used);
            smemclr(&t->ws_blocks[i], sizeof(t->ws_blocks[i]));
        }
        file_result(b, WS_OK, ptrlen_from_strbuf(data), NULL);
        strbuf_free(data);
    } else if (op == WS_PREVIOUS && wgs->ws_previous) {
        file_result(b, WS_OK, ptrlen_from_strbuf(wgs->ws_previous), NULL);
    } else if (op == WS_IMAGEPATH && !disabled && wgs->image_path[0]) {
        file_result(b, WS_OK, ptrlen_from_asciz(wgs->image_path), NULL);
    } else if (op == WS_READY && !disabled && size == 0) {
        unsigned char ready = wgs->ws_started && wgs->backend &&
            backend_sendok(wgs->backend);
        file_result(b, WS_OK, make_ptrlen(&ready,1), NULL);
    } else if (op == WS_KEYTEST && !disabled && size == 2 &&
               wgs->term && r->u[9+path] >= 'A' && r->u[9+path] <= 'D' &&
               r->u[10+path] >= '0' && r->u[10+path] <= '7') {
        Terminal *term = wgs->term;
        unsigned flags = r->u[10+path] - '0';
        bool consumed = false;
        char bytes[64];
        bytes[0] = (term->xterm_mouse && !term->xterm_mouse_forbidden ? 1 : 0)
            | (term->mouse_override ? 2 : 0)
            | (term->app_cursor_keys && !term->no_applic_c ? 4 : 0);
        int n = format_arrow_key(bytes+2, term, r->u[9+path],
                                 flags & 1, flags & 2, flags & 4, &consumed);
        if ((flags & 4) && !consumed) {
            bytes[1] = 27;
            n++;
        } else {
            memmove(bytes+1, bytes+2, n);
        }
        file_result(b, WS_OK, make_ptrlen(bytes, n+1), NULL);
    } else if (op == WS_PICK && !disabled && size >= 2 && size <= 8 &&
               *(const char *)body.ptr == '#') {
        /* Each Ctrl click owns a snapshot until the host consumes it.
         * Never substitute a newer click while a pane lookup is running. */
        const unsigned char *s = body.ptr;
        unsigned id = 0;
        for (size_t i = 1; i < size; i++) {
            if (s[i] < '0' || s[i] > '9') { id = 0; break; }
            id = id*10 + s[i]-'0';
        }
        unsigned slot = id % lenof(wgs->ws_queue);
        strbuf *row = wgs->ws_queue[slot].data;
        if (id && row && wgs->ws_queue[slot].id == id) {
            wgs->ws_queue[slot].data = NULL;
            file_result(b, WS_OK, ptrlen_from_strbuf(row), NULL);
            strbuf_free(row);
        } else {
            file_result(b, WS_FAILED, make_ptrlen(NULL, 0), NULL);
        }
    } else if (op == WS_PICK && !disabled && wgs->ws_pick &&
               size == 1 && *(const unsigned char *)body.ptr == wgs->ws_pick_kind) {
        strbuf *row = wgs->ws_pick;
        KillTimer(wgs->term_hwnd, 0x5453);
        wgs->ws_pick = NULL;
        if (row->len <= WS_FRAME_BYTES)
            file_result(b, WS_OK, ptrlen_from_strbuf(row), NULL);
        else
            file_result(b, WS_FAILED, make_ptrlen(NULL, 0), NULL);
        strbuf_free(row);
    } else if (op == WS_SCREEN && !disabled && !wgs->ws_history) {
        wgs->ws_history = strbuf_new_nm();
        term_copy_screen(wgs->term, WS_HISTORY_CLIP);
        strbuf *screen = wgs->ws_history;
        wgs->ws_history = NULL;
        size_t skip = screen->len > 65536 ? screen->len - 65536 : 0;
        file_result(b, WS_OK, make_ptrlen(screen->u + skip, screen->len - skip), NULL);
        strbuf_free(screen);
    } else if (op == WS_HISTORY) {
        int dest = WS_HISTORY_CLIP;
        wgs->ws_history = strbuf_new_nm();
        term_copyall(wgs->term, &dest, 1);
        file_result(b, WS_OK, make_ptrlen(wgs->ws_history->u, wgs->ws_history->len), NULL);
        strbuf_free(wgs->ws_history);
        wgs->ws_history = NULL;
    } else if (!disabled && op == WS_PASTE_TEXT && size && size <= 8192 &&
               wgs->backend && backend_sendok(wgs->backend)) {
        wchar_t *text = snewn(size + 1, wchar_t);
        int n = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, body.ptr, (int)size,
                                    text, (int)size);
        text[n] = 0;
        for (int i = 0; i < n; i++)
            if (text[i] < 32 || text[i] == 127)
                n = 0;
        if (n)
            term_do_paste(wgs->term, text, n);
        sfree(text);
        file_result(b, n ? WS_OK : WS_FAILED, make_ptrlen(NULL, 0), NULL);
    } else if (!disabled && op == WS_PREVIEW && wgs->ws_preview) {
        strbuf *png = wgs->ws_preview;
        wgs->ws_preview = NULL;
        KillTimer(wgs->term_hwnd, 0x5452);
        file_result(b, WS_OK, make_ptrlen(png->u, png->len), NULL);
        strbuf_free(png);
    } else if (disabled || !ssh_workspace_file(
                   wgs->backend, op, make_ptrlen(r->u+9, path), body, file_result, b)) {
        file_result(b, WS_UNAVAILABLE, make_ptrlen(NULL, 0), NULL);
    }
    strbuf_free(r);
    b->request = strbuf_new_nm();
    return 0;
}

void workstation_files_init(WinGuiSeat *wgs)
{
    HANDLE in = GetStdHandle(STD_INPUT_HANDLE), out = GetStdHandle(STD_OUTPUT_HANDLE);
    if (GetFileType(in) != FILE_TYPE_PIPE || GetFileType(out) != FILE_TYPE_PIPE)
        return;
    SetHandleInformation(in, HANDLE_FLAG_INHERIT, 0);
    SetHandleInformation(out, HANDLE_FLAG_INHERIT, 0);
    /* The tab has one seat for the lifetime of the GUI process. */
    FileBridge *b = snew(FileBridge);
    memset(b, 0, sizeof(*b));
    b->seat = wgs;
    b->request = strbuf_new_nm();
    b->out = handle_output_new(out, files_sent, b, 0);
    handle_input_new(in, files_input, b, 0);
}

static strbuf *read_png(HGLOBAL mem)
{
    static const unsigned char signature[] = {137,80,78,71,13,10,26,10};
    SIZE_T n = GlobalSize(mem);
    if (n < 33 || n > WS_IMAGE_LIMIT)
        return NULL;
    const unsigned char *data = GlobalLock(mem);
    if (!data)
        return NULL;
    strbuf *out = NULL;
    if (!memcmp(data, signature, sizeof(signature)) &&
        !memcmp(data + 12, "IHDR", 4)) {
        /* GlobalSize may exceed the requested size. Stop at IEND to avoid
         * uploading unrelated padding bytes from a clipboard allocation. */
        size_t pos = 8;
        while (n - pos >= 12) {
            size_t chunk = GET_32BIT_MSB_FIRST(data + pos);
            if (chunk > n - pos - 12)
                break;
            if (chunk == 0 && !memcmp(data + pos + 4, "IEND", 4)) {
                out = strbuf_new_nm();
                put_data(out, data, pos + 12);
                break;
            }
            pos += 12 + chunk;
        }
    }
    GlobalUnlock(mem);
    return out;
}

/* Win+Shift+S also provides a bitmap. WIC encodes it in memory, without
 * writing screenshots to a local temporary directory. */
static strbuf *bitmap_png(HBITMAP bitmap)
{
    BITMAP info;
    if (!GetObject(bitmap, sizeof(info), &info) ||
        info.bmWidth <= 0 || info.bmHeight <= 0 ||
        (uint64_t)info.bmWidth * info.bmHeight > 16777216)
        return NULL;
    IWICImagingFactory *factory = NULL;
    IWICBitmap *source = NULL;
    IWICBitmapEncoder *encoder = NULL;
    IWICBitmapFrameEncode *frame = NULL;
    IStream *stream = NULL;
    HGLOBAL mem;
    strbuf *out = NULL;
    WICPixelFormatGUID fmt = GUID_WICPixelFormat24bppBGR;
    if (SUCCEEDED(CoCreateInstance(&CLSID_WICImagingFactory, NULL,
                                   CLSCTX_INPROC_SERVER, &IID_IWICImagingFactory,
                                   (void **)&factory)) &&
        SUCCEEDED(IWICImagingFactory_CreateBitmapFromHBITMAP(
                      factory, bitmap, NULL, WICBitmapIgnoreAlpha, &source)) &&
        SUCCEEDED(CreateStreamOnHGlobal(NULL, TRUE, &stream)) &&
        SUCCEEDED(IWICImagingFactory_CreateEncoder(
                      factory, &GUID_ContainerFormatPng, NULL, &encoder)) &&
        SUCCEEDED(IWICBitmapEncoder_Initialize(encoder, stream, WICBitmapEncoderNoCache)) &&
        SUCCEEDED(IWICBitmapEncoder_CreateNewFrame(encoder, &frame, NULL)) &&
        SUCCEEDED(IWICBitmapFrameEncode_Initialize(frame, NULL)) &&
        SUCCEEDED(IWICBitmapFrameEncode_SetSize(frame, info.bmWidth, info.bmHeight)) &&
        SUCCEEDED(IWICBitmapFrameEncode_SetPixelFormat(frame, &fmt)) &&
        SUCCEEDED(IWICBitmapFrameEncode_WriteSource(frame, (IWICBitmapSource *)source, NULL)) &&
        SUCCEEDED(IWICBitmapFrameEncode_Commit(frame)) &&
        SUCCEEDED(IWICBitmapEncoder_Commit(encoder)) &&
        SUCCEEDED(GetHGlobalFromStream(stream, &mem)))
        out = read_png(mem);
    if (frame) IWICBitmapFrameEncode_Release(frame);
    if (encoder) IWICBitmapEncoder_Release(encoder);
    if (stream) IStream_Release(stream);
    if (source) IWICBitmap_Release(source);
    if (factory) IWICImagingFactory_Release(factory);
    return out;
}

static void image_done(void *ctx, const char *path, const char *error)
{
    WinGuiSeat *wgs = ctx;
    wgs->image_error = error;
    if (path)
        strcpy(wgs->image_path, path);
    wgs->image_complete = true;
    PostMessage(wgs->term_hwnd, WM_IMAGE_READY, 0, 0);
}

void workstation_paste_result(WinGuiSeat *wgs)
{
    if (!wgs->image_complete)
        return;
    wgs->image_complete = wgs->image_busy = false;
    if (!wgs->backend || wgs->session_closed)
        return;
    if (workstation_tab)
        PostMessage(GetAncestor(wgs->term_hwnd, GA_ROOT), WM_TAB_EVENT,
                    wgs->image_error ? 6 : 5, (LPARAM)wgs->term_hwnd);
    if (wgs->image_error) {
        MessageBox(wgs->term_hwnd, wgs->image_error, "PuTTY | Image upload",
                   MB_ICONWARNING | MB_OK);
        return;
    }
    wchar_t path[WS_PATH_SIZE];
    size_t n = strlen(wgs->image_path);
    for (size_t i = 0; i <= n; i++)
        path[i] = (unsigned char)wgs->image_path[i];
    term_do_paste(wgs->term, path, n);
}

bool workstation_paste(WinGuiSeat *wgs, bool repeat)
{
    int mode = conf_get_int(wgs->conf, CONF_workstation_paste);
    if ((mode != WS_PASTE_AUTO && mode != WS_PASTE_ASK) ||
        conf_get_int(wgs->conf, CONF_protocol) != PROT_SSH)
        return false;
    UINT png_format = RegisterClipboardFormatW(L"PNG");
    bool files = workstation_tab &&
        (GetWindowLongPtr(wgs->term_hwnd, GWL_STYLE) & WS_CHILD) &&
        IsClipboardFormatAvailable(CF_HDROP);
    if (!files && !IsClipboardFormatAvailable(CF_BITMAP) &&
        !(png_format && IsClipboardFormatAvailable(png_format)))
        return false;             /* keep original Ctrl+V for other data */
    if (repeat || wgs->image_busy)
        return true;
    if (!wgs->backend || !backend_sendok(wgs->backend)) {
        MessageBeep(MB_ICONWARNING);
        return true;
    }

    int logging = conf_get_int(wgs->conf, CONF_logtype);
    if (logging == LGTYP_PACKETS || logging == LGTYP_SSHRAW) {
        MessageBox(wgs->term_hwnd,
                   "Clipboard upload is disabled while SSH packet logging is active.",
                   "PuTTY | Image upload", MB_ICONWARNING | MB_OK);
        return true;
    }
    if (files) {
        /* The host reads the file list once and asks for confirmation.
         * Never acknowledge a cut or overwrite the user's clipboard. */
        PostMessage(GetAncestor(wgs->term_hwnd, GA_ROOT), WM_TAB_EVENT, 34,
                    (LPARAM)wgs->term_hwnd);
        return true;
    }
    wgs->image_busy = true;
    strbuf *png = NULL;
    if (OpenClipboard(wgs->term_hwnd)) {
        HANDLE mem = png_format ? GetClipboardData(png_format) : NULL;
        if (mem) png = read_png(mem);
        if (!png) {
            HBITMAP bitmap = GetClipboardData(CF_BITMAP);
            if (bitmap) png = bitmap_png(bitmap);
        }
        CloseClipboard();
    }
    if (!png) {
        image_done(wgs, NULL, "Cannot read the clipboard image. Try a smaller screenshot (16 MiB PNG maximum).");
        return true;
    }
    if (workstation_tab && (GetWindowLongPtr(wgs->term_hwnd, GWL_STYLE) & WS_CHILD)) {
        /* Embedded tabs resolve the destination in the host, even without
         * cropping. Carry the effective native paste policy with the PNG. */
        put_byte(png, mode);
        if (wgs->ws_preview)
            strbuf_free(wgs->ws_preview);
        wgs->ws_preview = png;
        wgs->image_busy = false;
        SetTimer(wgs->term_hwnd, 0x5452, 15000, NULL);
        PostMessage(GetAncestor(wgs->term_hwnd, GA_ROOT), WM_TAB_EVENT, 4,
                    (LPARAM)wgs->term_hwnd);
        return true;
    }
    if (mode == WS_PASTE_ASK && !wgs->image_trusted) {
        char *prompt = dupprintf(
            "Upload the clipboard image to %s (port %d)?\n\n"
            "Ctrl+V will upload images to /tmp on this SSH connection "
            "until you disconnect. Images stay on the workstation.",
            conf_get_str(wgs->conf, CONF_host), conf_get_int(wgs->conf, CONF_port));
        int answer = MessageBox(wgs->term_hwnd, prompt, "PuTTY | Image upload",
                                MB_ICONQUESTION | MB_YESNO | MB_DEFBUTTON2);
        sfree(prompt);
        if (answer != IDYES || !wgs->image_busy || !wgs->backend) {
            strbuf_free(png);
            wgs->image_busy = false;
            return true;
        }
        wgs->image_trusted = true;
    }
    if (!ssh_image_upload(wgs->backend, png, image_done, wgs)) {
        strbuf_free(png);
        image_done(wgs, NULL, "Image paste needs an active SSH-2 terminal with SFTP.");
    }
    return true;
}
