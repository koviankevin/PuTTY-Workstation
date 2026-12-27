/* Bounded SFTP v3 operations on the live SSH transport. Image paste always
 * generates its own random path. File browsing never invokes a shell. */
#include "putty.h"
#include "ssh.h"
#include "channel.h"
#include "sftp.h"
#include "workstation.h"

enum { IMG_BLOCK = 32768, IMG_WINDOW = 8, IMG_MAX_REPLY = 65536 };
typedef struct WorkspaceTransfer {
    Channel chan;
    SshChannel *sc;
    ImageResult done;
    FileResult file_done;
    unsigned op, error, entries;
    uint64_t position;
    char *remote;
    void *ctx;
    strbuf *payload, *rx;
    char path[WS_PATH_SIZE];
    unsigned char handle[256];
    size_t handle_len, offset;
    uint32_t serial, pending[IMG_WINDOW];
    unsigned outstanding;
    enum {
        IMG_OPENING, IMG_SUBSYSTEM, IMG_VERSION, IMG_HANDLE,
        IMG_WRITING, IMG_READING, IMG_INSPECT, IMG_PAUSED, IMG_CLOSING, IMG_FINISHED
    } state;
} WorkspaceTransfer;

static WorkspaceTransfer *upload(Channel *chan)
{
    return container_of(chan, WorkspaceTransfer, chan);
}

static void finish(WorkspaceTransfer *u, const char *error)
{
    if (u->state == IMG_FINISHED)
        return;
    u->state = IMG_FINISHED;
    expire_timer_context(u);
    if (u->file_done) {
        ptrlen data = make_ptrlen(u->payload->s, error || u->op == WS_PUT ?
                                   0 : u->payload->len);
        u->file_done(u->ctx, error ? u->error : WS_OK, data, NULL);
    } else {
        u->done(u->ctx, error ? NULL : u->path, error);
    }
    strbuf_free(u->payload);
    u->payload = NULL;
    sfree(u->remote);
    u->remote = NULL;
}

static void stop_upload(WorkspaceTransfer *u, const char *error)
{
    if (u->state == IMG_FINISHED)
        return;
    finish(u, error);
    sshfwd_write_eof(u->sc);
}

static void timed_out(void *ctx, unsigned long now)
{
    WorkspaceTransfer *u = ctx;
    /* An SSH OPEN or subsystem request may still be outstanding. Keep
     * the channel alive to consume the reply, without starting a transfer. */
    u->error = WS_TIMEOUT;
    stop_upload(u, "SFTP timed out. No path was pasted.");
}

static void refresh_timeout(WorkspaceTransfer *u)
{
    expire_timer_context(u);
    schedule_timer(90 * TICKSPERSEC, timed_out, u);
}

static strbuf *packet(WorkspaceTransfer *u, unsigned code)
{
    strbuf *p = strbuf_new();
    put_uint32(p, 0);
    put_byte(p, code);
    /* Zero is reserved for a vacant pipeline slot, including after wrap. */
    if (code != SSH_FXP_INIT && ++u->serial == 0)
        u->serial++;
    put_uint32(p, code == SSH_FXP_INIT ? SFTP_PROTO_VERSION : u->serial);
    return p;
}

static void transmit(WorkspaceTransfer *u, strbuf *p)
{
    PUT_32BIT_MSB_FIRST(p->u, p->len - 4);
    sshfwd_write(u->sc, p->s, p->len);
    strbuf_free(p);
}

/* Hand one frame to the client, then wait for the pipe reader/writer.
 * The SSH channel stays open, with no outstanding wire requests. */
static void pause_file(WorkspaceTransfer *u)
{
    u->state = IMG_PAUSED;
    ptrlen block = make_ptrlen(u->payload->s, u->op == WS_GET ? u->payload->len : 0);
    u->file_done(u->ctx, WS_MORE, block, u);
    strbuf_clear(u->payload);
    u->offset = 0;
    refresh_timeout(u);
}

static void write_more(WorkspaceTransfer *u)
{
    u->state = IMG_WRITING;
    for (int i = 0; i < IMG_WINDOW && u->offset < u->payload->len; i++) {
        if (u->pending[i])
            continue;
        size_t n = u->payload->len - u->offset;
        if (n > IMG_BLOCK)
            n = IMG_BLOCK;
        strbuf *p = packet(u, SSH_FXP_WRITE);
        put_string(p, u->handle, u->handle_len);
        put_uint64(p, u->position);
        u->position += n;
        put_string(p, u->payload->u + u->offset, n);
        u->offset += n;
        u->pending[i] = u->serial;
        u->outstanding++;
        transmit(u, p);
    }
    if (!u->outstanding) {
        if (u->op == WS_PUT && u->payload->len) {
            pause_file(u);
            return;
        }
        u->state = IMG_CLOSING;
        strbuf *p = packet(u, SSH_FXP_CLOSE);
        put_string(p, u->handle, u->handle_len);
        transmit(u, p);
    }
}

static void read_more(WorkspaceTransfer *u, bool close)
{
    u->state = close ? IMG_CLOSING : IMG_READING;
    strbuf *p = packet(u, close ? SSH_FXP_CLOSE :
                       u->op == WS_LIST ? SSH_FXP_READDIR : SSH_FXP_READ);
    put_string(p, u->handle, u->handle_len);
    if (!close && u->op == WS_GET) {
        put_uint64(p, u->position);
        size_t remaining = WS_FRAME_BYTES - u->payload->len;
        put_uint32(p, remaining < IMG_BLOCK ? remaining : IMG_BLOCK);
    }
    transmit(u, p);
}

void file_channel_resume(void *stream, ptrlen block, bool cancel)
{
    WorkspaceTransfer *u = stream;
    assert(u->state == IMG_PAUSED);
    if (cancel || block.len > WS_FRAME_BYTES || (u->op == WS_GET && block.len)) {
        stop_upload(u, "File transfer cancelled.");
        return;
    }
    refresh_timeout(u);
    if (u->op == WS_PUT) {
        put_data(u->payload, block.ptr, block.len);
        write_more(u);
    } else {
        read_more(u, false);
    }
}

/* Forward only name, mode and size. Do not use the server's longname. */
static bool names(WorkspaceTransfer *u, BinarySource *src)
{
    uint32_t count = get_uint32(src);
    if (!count || count > 4096 - u->entries) {
        u->error = WS_LIMIT;
        return false;
    }
    u->entries += count;
    while (count--) {
        ptrlen name = get_string(src);
        get_string(src);
        uint32_t flags = get_uint32(src);
        if (get_err(src) || flags & ~0x8000000fu || name.len > 4096)
            return false;
        uint64_t size = flags & SSH_FILEXFER_ATTR_SIZE ?
            get_uint64(src) : UINT64_MAX;
        if (flags & SSH_FILEXFER_ATTR_UIDGID)
            get_uint64(src);
        uint32_t mode = flags & SSH_FILEXFER_ATTR_PERMISSIONS ?
            get_uint32(src) : 0;
        if (flags & SSH_FILEXFER_ATTR_ACMODTIME)
            get_uint64(src);
        if (flags & SSH_FILEXFER_ATTR_EXTENDED) {
            uint32_t n = get_uint32(src);
            if (n > 1024)
                return false;
            while (n--) {
                get_string(src);
                get_string(src);
            }
        }
        if (get_err(src) || u->payload->len + name.len + 16 > WS_DIRECTORY_BYTES)
            return false;
        put_stringpl(u->payload, name);
        put_uint32(u->payload, mode);
        put_uint64(u->payload, size);
    }
    return !get_avail(src);
}

static void reply(WorkspaceTransfer *u)
{
    BinarySource src[1];
    BinarySource_BARE_INIT(src, u->rx->u + 4, u->rx->len - 4);
    unsigned type = get_byte(src);
    uint32_t id = get_uint32(src);
    if (get_err(src))
        goto invalid;
    refresh_timeout(u);
    if (u->state == IMG_VERSION) {
        if (type != SSH_FXP_VERSION || id != SFTP_PROTO_VERSION) {
            stop_upload(u, "The workstation does not support SFTP v3.");
            return;
        }
        if (u->op == WS_MKDIR || u->op == WS_CLEAN) {
            strbuf *request = packet(u, u->op == WS_MKDIR ? SSH_FXP_MKDIR : SSH_FXP_REMOVE);
            put_stringz(request, u->remote);
            if (u->op == WS_MKDIR) {
                put_uint32(request, SSH_FILEXFER_ATTR_PERMISSIONS);
                put_uint32(request, 0700);
            }
            u->state = IMG_CLOSING;
            transmit(u, request);
            return;
        }
        strbuf *p = packet(u, u->op == WS_LIST ? SSH_FXP_OPENDIR : SSH_FXP_OPEN);
        put_stringz(p, u->remote ? u->remote : u->path);
        if (u->op == WS_GET) {
            put_uint32(p, SSH_FXF_READ);
            put_uint32(p, 0);
        } else if (u->op != WS_LIST) {
            put_uint32(p, u->op == WS_PUT && u->position ?
                       SSH_FXF_WRITE : SSH_FXF_WRITE | SSH_FXF_CREAT | SSH_FXF_EXCL);
            put_uint32(p, SSH_FILEXFER_ATTR_PERMISSIONS);
            put_uint32(p, 0600);
        }
        u->state = IMG_HANDLE;
        transmit(u, p);
        return;
    }
    if (u->state == IMG_HANDLE && id == u->serial) {
        if (type == SSH_FXP_STATUS) {
            u->error = WS_DENIED;
            stop_upload(u, "Cannot create a private image in /tmp. Check permissions and quota.");
            return;
        }
        if (type != SSH_FXP_HANDLE)
            goto invalid;
        ptrlen handle = get_string(src);
        if (get_err(src) || handle.len > sizeof(u->handle))
            goto invalid;
        memcpy(u->handle, handle.ptr, handle.len);
        u->handle_len = handle.len;
        if (u->op == WS_LIST || u->op == WS_GET)
            read_more(u, false);
        else
            write_more(u);
        return;
    }
    if (u->state == IMG_READING && id == u->serial) {
        if (type == SSH_FXP_STATUS) {
            if (get_uint32(src) != SSH_FX_EOF || get_err(src))
                goto invalid;
            read_more(u, true);
            return;
        }
        if (u->op == WS_LIST && type == SSH_FXP_NAME) {
            if (!names(u, src))
                goto invalid;
        } else if (u->op == WS_GET && type == SSH_FXP_DATA) {
            ptrlen block = get_string(src);
            if (get_err(src) || !block.len || block.len > IMG_BLOCK || get_avail(src))
                goto invalid;
            if (block.len > WS_FRAME_BYTES - u->payload->len ||
                UINT64_MAX - u->position < block.len)
                goto invalid;
            put_data(u->payload, block.ptr, block.len);
            u->position += block.len;
            if (u->payload->len == WS_FRAME_BYTES) {
                pause_file(u);
                return;
            }
        } else {
            goto invalid;
        }
        read_more(u, false);
        return;
    }
    if (type != SSH_FXP_STATUS)
        goto invalid;
    uint32_t status = get_uint32(src);
    if (get_err(src))
        goto invalid;
    if (status != SSH_FX_OK) {
        if (u->op == WS_MKDIR || u->op == WS_CLEAN)
            u->error = WS_DENIED;
        stop_upload(u, "SFTP could not finish writing the image. No path was pasted.");
        return;
    }
    if (u->state == IMG_WRITING && id) {
        for (int i = 0; i < IMG_WINDOW; i++) {
            if (u->pending[i] == id) {
                u->pending[i] = 0;
                u->outstanding--;
                write_more(u);
                return;
            }
        }
    } else if (u->state == IMG_CLOSING && id == u->serial) {
        stop_upload(u, NULL);
        return;
    }
  invalid:
    stop_upload(u, "Unexpected SFTP reply. No path was pasted.");
}

static size_t receive_data(Channel *chan, bool err, const void *data, size_t len)
{
    WorkspaceTransfer *u = upload(chan);
    const unsigned char *in = data;
    if (err)
        return 0;
    if (u->state == IMG_INSPECT) {
        size_t limit = (ws_query(u->op)) ?
            WS_FRAME_BYTES : 65536;
        if (len > limit - u->payload->len)
            stop_upload(u, "Too much status output.");
        else
            put_data(u->payload, data, len);
        return 0;
    }
    /* SSH may split or coalesce SFTP packets at any byte boundary. */
    while (len && u->state != IMG_FINISHED) {
        size_t need = 4;
        if (u->rx->len >= 4) {
            uint32_t body = GET_32BIT_MSB_FIRST(u->rx->u);
            if (body < 5 || body > IMG_MAX_REPLY) {
                stop_upload(u, "Invalid SFTP packet size.");
                break;
            }
            need += body;
        }
        size_t n = need - u->rx->len;
        if (n > len)
            n = len;
        put_data(u->rx, in, n);
        in += n;
        len -= n;
        if (need > 4 && u->rx->len == need) {
            reply(u);
            strbuf_clear(u->rx);
        }
    }
    return 0;
}

static void start_query(WorkspaceTransfer *u)
{
    static const char health[] =
#include "ws-health.inc"
        ;
    if (u->op == WS_HEALTH) {
        sshfwd_start_command(u->sc, true, health);
        return;
    }
    static const char agents[] =
#include "ws-agents.inc"
        ;
    static const char diff[] =
#include "ws-diff.inc"
        ;
    static const char studio[] =
#include "ws-agents.inc"
        "\n"
#include "ws-studio.inc"
        ;
    const char *script = u->op == WS_STUDIO ? studio :
        u->op == WS_GIT_DIFF ? diff : agents;
    strbuf *cmd = strbuf_new();
    put_datapl(cmd, PTRLEN_LITERAL("python3 -I -c '"));
    for (; *script; script++) {
        if (*script == '\'')
            put_datapl(cmd, PTRLEN_LITERAL("'\\''"));
        else
            put_byte(cmd, *script);
    }
    put_byte(cmd, '\'');
    if (u->op == WS_LAUNCH_CODEX)
        put_datapl(cmd, PTRLEN_LITERAL(" codex"));
    if (u->op == WS_LAUNCH_CLAUDE)
        put_datapl(cmd, PTRLEN_LITERAL(" claude"));
    if (u->op == WS_SUMMARY)
        put_datapl(cmd, PTRLEN_LITERAL(" summary"));
    if (u->op == WS_STUDIO)
        put_datapl(cmd, PTRLEN_LITERAL(" studio"));
    else if (u->op != WS_AGENT_STATUS) {
        put_byte(cmd, ' ');
        base64_encode_bs(BinarySink_UPCAST(cmd), ptrlen_from_asciz(u->remote), 0);
    }
    sshfwd_start_command(u->sc, true, cmd->s);
    strbuf_free(cmd);
}

static void opened(Channel *chan)
{
    WorkspaceTransfer *u = upload(chan);
    if (u->state == IMG_FINISHED)
        return;
    u->state = IMG_SUBSYSTEM;
    /* Selecting an existing pane requires an explicit user action. */
    if (ws_query(u->op)) {
        start_query(u);
        return;
    }
    if (u->op == WS_AI_LIST) {
        sshfwd_start_command(u->sc, true,
            "tmux list-panes -a -F '#{session_id}|#{session_created}|#{window_id}|#{pane_id}|"
            "#{window_active}|#{pane_active}|#{pane_dead}|#{session_attached}|#{pane_current_command}|"
            "#{session_name}|#{window_name}|#{pane_title}' 2>/dev/null");
        return;
    }
    if (u->op == WS_AI_CAPTURE || u->op == WS_AI_FOCUS) {
        char *cmd = ws_pane_command(u->remote, u->op);
        if (!cmd) {
            stop_upload(u, "Invalid tmux pane identity.");
            return;
        }
        sshfwd_start_command(u->sc, true, cmd);
        sfree(cmd);
        return;
    }
    if (u->op == WS_SESSIONS) {
        sshfwd_start_command(u->sc, true,
            "tmux list-sessions -F '#{session_id}|#{session_windows}|#{session_created}|#{session_name}' 2>/dev/null");
        return;
    }
    if (u->op == WS_PANES) {
        sshfwd_start_command(u->sc, true,
            "tmux list-panes -a -F '#{session_id}|#{session_created}|#{?window_active,#{?pane_active,A,1},0}|"
            "#{pane_id}|#{pane_left}|#{pane_top}|#{pane_width}|#{pane_height}|"
            "#{window_width}|#{window_height}|#{session_name}|#{pane_current_path}' 2>/dev/null");
        return;
    }
    if (u->op == WS_CAPTURE) {
        /* Only decimal session ids pass ssh_workspace_file. Stay on the
         * selected pane, without changing clients, keys or copy mode. */
        char *cmd = dupprintf(
            "tmux display-message -p -t '$%s:' "
            "'#{session_id}|#{session_created}|#{pane_id}|#{pane_current_command}|#{pane_current_path}' "
            "2>/dev/null && tmux capture-pane -p -t '$%s:' -S -80 2>/dev/null",
            u->remote, u->remote);
        sshfwd_start_command(u->sc, true, cmd);
        sfree(cmd);
        return;
    }
    if (u->op == WS_INSPECT) {
        sshfwd_start_command(u->sc, true,
            "export LC_ALL=C; "
            "awk '/^cpu / {printf \"cpu %.0f %.0f\\n\",$2+$3+$4+$5+$6+$7+$8+$9,$5+$6;exit}' /proc/stat 2>/dev/null; "
            "awk '/^MemTotal:/ {t=$2} /^MemAvailable:/ {a=$2} END{if(t>0) printf \"ram %.0f %.0f\\n\",t-a,t}' /proc/meminfo 2>/dev/null; "
            "df -Pk \"$HOME\" 2>/dev/null | awk 'NR==2{print \"disk\",$3,$2}'; "
            "nvidia-smi --query-gpu=utilization.gpu --format=csv,noheader,nounits 2>/dev/null | awk 'NR==1 {print \"gpu\",$1}'; "
            "sleep 1; awk '/^cpu / {printf \"cpu %.0f %.0f\\n\",$2+$3+$4+$5+$6+$7+$8+$9,$5+$6;exit}' /proc/stat 2>/dev/null");
        return;
    }
    if (!sshfwd_start_subsystem(u->sc, true, "sftp"))
        stop_upload(u, "Cannot start SFTP.");
}

static void refused(Channel *chan, const char *msg)
{
    finish(upload(chan), "The SSH server refused an additional session channel.");
}

static void response(Channel *chan, bool ok)
{
    WorkspaceTransfer *u = upload(chan);
    if (u->state != IMG_SUBSYSTEM)
        return;
    if (!ok) {
        u->error = WS_UNAVAILABLE;
        stop_upload(u, "This SSH server refused the SFTP subsystem.");
        return;
    }
    if (u->op == WS_INSPECT || u->op == WS_SESSIONS || u->op == WS_CAPTURE ||
        u->op == WS_PANES || u->op == WS_AI_LIST || u->op == WS_AI_CAPTURE ||
        u->op == WS_AI_FOCUS || ws_query(u->op)) {
        u->state = IMG_INSPECT;
        if (u->op == WS_STUDIO)
            sshfwd_write(u->sc, u->rx->s, u->rx->len);
        return;
    }
    u->state = IMG_VERSION;
    transmit(u, packet(u, SSH_FXP_INIT));
}

static void eof(Channel *chan)
{
    WorkspaceTransfer *u = upload(chan);
    stop_upload(u, u->state == IMG_INSPECT ? NULL : "SFTP closed before transfer ended.");
}

static void release_channel(Channel *chan)
{
    WorkspaceTransfer *u = upload(chan);
    finish(u, "The SSH connection closed during upload.");
    strbuf_free(u->rx);
    sfree(u);
}

static void wanted(Channel *chan, bool on) { /* bounded by IMG_WINDOW */ }
static char *log_close(Channel *chan) { return dupstr("Workstation SFTP channel closed"); }

static const ChannelVtable image_vt = {
    .free = release_channel,
    .open_confirmation = opened, .open_failed = refused,
    .send = receive_data, .send_eof = eof,
    .set_input_wanted = wanted, .log_close_msg = log_close,
    .want_close = chan_default_want_close,
    .rcvd_exit_status = chan_no_exit_status,
    .rcvd_exit_signal = chan_no_exit_signal,
    .rcvd_exit_signal_numeric = chan_no_exit_signal_numeric,
    .run_shell = chan_no_run_shell, .run_command = chan_no_run_command,
    .run_subsystem = chan_no_run_subsystem,
    .enable_x11_forwarding = chan_no_enable_x11_forwarding,
    .enable_agent_forwarding = chan_no_enable_agent_forwarding,
    .allocate_pty = chan_no_allocate_pty, .set_env = chan_no_set_env,
    .send_break = chan_no_send_break, .send_signal = chan_no_send_signal,
    .change_window_size = chan_no_change_window_size,
    .request_response = response,
};

void image_channel_start(ConnectionLayer *cl, strbuf *payload, ImageResult cb, void *ctx)
{
    WorkspaceTransfer *u = snew(WorkspaceTransfer);
    memset(u, 0, sizeof(*u));
    u->chan.vt = &image_vt;
    u->payload = payload;
    u->rx = strbuf_new();
    u->done = cb;
    u->ctx = ctx;
    unsigned char nonce[16];
    random_read(nonce, sizeof(nonce));
    static const char prefix[] = "/tmp/putty-";
    strcpy(u->path, prefix);
    for (size_t i = 0; i < sizeof(nonce); i++)
        sprintf(u->path + sizeof(prefix) - 1 + i * 2, "%02x", (unsigned)nonce[i]);
    strcat(u->path, ".png");
    u->sc = ssh_session_open(cl, &u->chan);
    refresh_timeout(u);
}

void file_channel_start(ConnectionLayer *cl, unsigned op, ptrlen path,
                        ptrlen body, FileResult cb, void *ctx)
{
    WorkspaceTransfer *u = snew(WorkspaceTransfer);
    memset(u, 0, sizeof(*u));
    u->chan.vt = &image_vt;
    u->op = op;
    u->error = WS_FAILED;
    u->remote = mkstr(path);
    u->payload = strbuf_new_nm();
    if (op == WS_GET && body.len == 8)
        u->position = GET_64BIT_MSB_FIRST(body.ptr);
    else if (op == WS_RESUME) {
        u->op = WS_PUT;
        u->position = GET_64BIT_MSB_FIRST(body.ptr);
        put_data(u->payload, (const char *)body.ptr + 8, body.len - 8);
    } else if (op == WS_PUT)
        put_data(u->payload, body.ptr, body.len);
    u->rx = strbuf_new_nm();
    if (op == WS_STUDIO) {
        put_data(u->rx, body.ptr, body.len);
        put_byte(u->rx, '\n');
    }
    u->file_done = cb;
    u->ctx = ctx;
    u->sc = ssh_session_open(cl, &u->chan);
    refresh_timeout(u);
}
