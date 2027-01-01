#ifndef PUTTY_WORKSTATION_H
#define PUTTY_WORKSTATION_H

enum { WS_PASTE_OFF, WS_PASTE_ASK, WS_PASTE_AUTO };
#define WS_IMAGE_LIMIT (16u * 1024u * 1024u)
#define WS_PATH_SIZE 64
/* Only individual messages are bounded. A file is a sequence of frames. */
#define WS_FRAME_BYTES (256u * 1024u)
#define WS_DIRECTORY_BYTES (4096u * (4096u + 16u))
#define WS_DIRECTORY_ENTRIES 65536u
enum { WS_LIST = 1, WS_GET, WS_PUT, WS_NEXT, WS_ABORT, WS_MKDIR, WS_CLEAN, WS_PASTE_TEXT,
       WS_INSPECT, WS_HISTORY, WS_PREVIEW, WS_FORWARD = 13, WS_PICK = 15,
       WS_SCREEN = 20, WS_HEALTH = 24, WS_STUDIO = 28, WS_KEYTEST,
       WS_READY, WS_RESUME, WS_PREVIOUS, WS_IMAGEPATH = 34, WS_CONTEXT,
       WS_NEXT_KEY, WS_RECORD, WS_LOCATE = 39, WS_PANE_URL = 40,
       WS_PANE_FILE = 41, WS_PANE_DROP = 42, WS_PANE_MAP = 43, WS_PANE_COPY = 44,
       WS_WORKSPACE = 45, WS_RETURN = 46, WS_PANE_HISTORY = 47, WS_PANE_SEARCH = 48 };
static inline bool ws_pane_pick(unsigned op)
{
    return op == WS_PANE_URL || op == WS_PANE_FILE || op == WS_PANE_DROP || op == WS_PANE_SEARCH;
}
static inline bool ws_query(unsigned op)
{
    return op == WS_HEALTH || op == WS_STUDIO || op == WS_LOCATE || op == WS_WORKSPACE ||
        ws_pane_pick(op) || op == WS_PANE_HISTORY || op == WS_PANE_MAP || op == WS_PANE_COPY;
}

int ssh_workspace_forward(Backend *, ptrlen, ptrlen);
enum { WS_OK, WS_UNAVAILABLE, WS_DENIED, WS_LIMIT, WS_FAILED, WS_TIMEOUT, WS_MORE };
typedef void (*FileResult)(void *, unsigned, ptrlen, void *continuation);
void file_channel_start(ConnectionLayer *, unsigned, ptrlen, ptrlen, FileResult, void *);
bool ssh_workspace_file(Backend *, unsigned, ptrlen, ptrlen, FileResult, void *);
void file_channel_resume(void *, ptrlen, bool);

/* Ownership of png transfers only on success. The callback runs on the
 * SSH event loop and must not enter a modal dialog or call into SSH. */
typedef void (*ImageResult)(void *, const char *path, const char *error);
void image_channel_start(ConnectionLayer *, strbuf *, ImageResult, void *);
bool ssh_image_upload(Backend *, strbuf *png, ImageResult, void *);
#endif
