#ifndef PUTTY_WORKSTATION_H
#define PUTTY_WORKSTATION_H

enum { WS_PASTE_OFF, WS_PASTE_ASK, WS_PASTE_AUTO };
enum { WS_SHELL, WS_TMUX, WS_HERDR, WS_CODEX, WS_TMUX_HERDR, WS_TMUX_CODEX };
#define WS_IMAGE_LIMIT (16u * 1024u * 1024u)
#define WS_PATH_SIZE 64
#define WS_FILE_LIMIT (16u * 1024u * 1024u)
enum { WS_LIST = 1, WS_GET, WS_PUT };
enum { WS_OK, WS_UNAVAILABLE, WS_DENIED, WS_LIMIT, WS_FAILED, WS_TIMEOUT };
typedef void (*FileResult)(void *, unsigned, ptrlen);
void file_channel_start(ConnectionLayer *, unsigned, ptrlen, ptrlen, FileResult, void *);
bool ssh_workspace_file(Backend *, unsigned, ptrlen, ptrlen, FileResult, void *);

/* Ownership of png transfers only on success. The callback runs on the
 * SSH event loop and must not enter a modal dialog or call into SSH. */
typedef void (*ImageResult)(void *, const char *path, const char *error);
void image_channel_start(ConnectionLayer *, strbuf *, ImageResult, void *);
bool ssh_image_upload(Backend *, strbuf *png, ImageResult, void *);
#endif
