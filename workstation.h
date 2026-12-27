#ifndef PUTTY_WORKSTATION_H
#define PUTTY_WORKSTATION_H

enum { WS_PASTE_OFF, WS_PASTE_ASK, WS_PASTE_AUTO };
enum { WS_SHELL, WS_TMUX, WS_HERDR, WS_CODEX, WS_TMUX_HERDR, WS_TMUX_CODEX,
       WS_CLAUDE, WS_TMUX_CLAUDE };
#define WS_IMAGE_LIMIT (16u * 1024u * 1024u)
#define WS_PATH_SIZE 64
/* Only individual messages are bounded. A file is a sequence of frames. */
#define WS_FRAME_BYTES (256u * 1024u)
#define WS_DIRECTORY_BYTES (4096u * (4096u + 16u))
enum { WS_LIST = 1, WS_GET, WS_PUT, WS_NEXT, WS_ABORT, WS_MKDIR, WS_CLEAN, WS_PASTE_TEXT,
       WS_INSPECT, WS_HISTORY, WS_PREVIEW, WS_SESSIONS, WS_FORWARD, WS_CAPTURE,
       WS_PICK, WS_PANES, WS_AI_LIST, WS_AI_CAPTURE, WS_AI_FOCUS, WS_SCREEN,
       WS_AI_RESTORE, WS_AGENT_STATUS, WS_GIT_DIFF, WS_HEALTH, WS_LAUNCH_CODEX,
       WS_LAUNCH_CLAUDE, WS_SUMMARY, WS_STUDIO, WS_KEYTEST, WS_READY,
       WS_RESUME, WS_PREVIOUS, WS_REPIN, WS_IMAGEPATH, WS_CONTEXT, WS_NEXT_KEY, WS_RECORD };
static inline bool ws_query(unsigned op)
{
    return op >= WS_AGENT_STATUS && op <= WS_STUDIO;
}

/* Names, paths, titles and captured output never enter the shell. Check
 * the numeric identity for snapshots, explicit switches and restores. */
static inline char *ws_pane_command(const char *key, unsigned op)
{
    char parts[4][13];
    for (int i = 0; i < 4; i++) {
        size_t n = strspn(key, "0123456789");
        if (!n || n > (i == 1 ? 12U : 10U) || key[n] != (i == 3 ? '\0' : '.'))
            return NULL;
        memcpy(parts[i], key, n);
        parts[i][n] = '\0';
        key += n+1;
    }
    char *target = dupprintf("$%s:@%s.%%%s", parts[0], parts[2], parts[3]);
    char *test = dupprintf(
        "[ \"$(tmux display-message -p -t '%s' "
        "'#{session_id}.#{session_created}.#{window_id}.#{pane_id}' 2>/dev/null)\" "
        "= '$%s.%s.@%s.%%%s' ]", target, parts[0], parts[1], parts[2], parts[3]);
    char *cmd;
    if (op == WS_AI_CAPTURE) {
        cmd = dupprintf(
            "%s && tmux display-message -p -t '%s' "
            "'#{session_id}|#{session_created}|#{pane_id}|#{pane_current_command}|#{pane_current_path}' "
            "2>/dev/null && tmux capture-pane -p -t '%s' -S -50 2>/dev/null",
            test, target, target);
    } else {
        char *focus = dupprintf(
            "%s && tmux select-window -t '$%s:@%s' 2>/dev/null && "
            "tmux select-pane -t '%s' 2>/dev/null",
            test, parts[0], parts[2], target);
        if (op == WS_AI_FOCUS)
            cmd = dupprintf("%s && echo OK", focus);
        else
            cmd = dupprintf(
                "if %s; then tmux attach-session -t '$%s'; "
                "else echo 'Saved tmux pane is unavailable. Check the AI panel.'; fi; "
                "exec \"${SHELL:-/bin/sh}\" -l", focus, parts[0]);
        sfree(focus);
    }
    sfree(test);
    sfree(target);
    return cmd;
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
