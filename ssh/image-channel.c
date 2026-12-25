/* A bounded SFTP v3 upload on an extra channel of the interactive transport.
 * There is no shell command, server-provided path, or second authentication. */
#include "putty.h"
#include "ssh.h"
#include "channel.h"
#include "sftp.h"
#include "workstation.h"

enum { IMG_BLOCK = 32768, IMG_WINDOW = 8, IMG_MAX_REPLY = 65536 };
typedef struct ImageUpload {
    Channel chan;
    SshChannel *sc;
    ImageResult done;
    void *ctx;
    strbuf *png, *rx;
    char path[WS_PATH_SIZE];
    unsigned char handle[256];
    size_t handle_len, offset;
    uint32_t serial, pending[IMG_WINDOW];
    unsigned outstanding;
    enum {
        IMG_OPENING, IMG_SUBSYSTEM, IMG_VERSION, IMG_HANDLE,
        IMG_WRITING, IMG_CLOSING, IMG_FINISHED
    } state;
} ImageUpload;

static ImageUpload *upload(Channel *chan)
{
    return container_of(chan, ImageUpload, chan);
}

static void finish(ImageUpload *u, const char *error)
{
    if (u->state == IMG_FINISHED)
        return;
    u->state = IMG_FINISHED;
    expire_timer_context(u);
    strbuf_free(u->png);
    u->png = NULL;
    u->done(u->ctx, error ? NULL : u->path, error);
}

static void stop_upload(ImageUpload *u, const char *error)
{
    if (u->state == IMG_FINISHED)
        return;
    finish(u, error);
    sshfwd_write_eof(u->sc);
}

static void timed_out(void *ctx, unsigned long now)
{
    ImageUpload *u = ctx;
    /* An SSH OPEN or subsystem request may still be outstanding. Keep
     * the channel alive to consume the reply, without starting a transfer. */
    stop_upload(u, "SFTP timed out. No path was pasted.");
}

static void refresh_timeout(ImageUpload *u)
{
    expire_timer_context(u);
    schedule_timer(90 * TICKSPERSEC, timed_out, u);
}

static strbuf *packet(ImageUpload *u, unsigned code)
{
    strbuf *p = strbuf_new();
    put_uint32(p, 0);
    put_byte(p, code);
    put_uint32(p, code == SSH_FXP_INIT ? SFTP_PROTO_VERSION : ++u->serial);
    return p;
}

static void transmit(ImageUpload *u, strbuf *p)
{
    PUT_32BIT_MSB_FIRST(p->u, p->len - 4);
    sshfwd_write(u->sc, p->s, p->len);
    strbuf_free(p);
}

static void write_more(ImageUpload *u)
{
    u->state = IMG_WRITING;
    for (int i = 0; i < IMG_WINDOW && u->offset < u->png->len; i++) {
        if (u->pending[i])
            continue;
        size_t n = u->png->len - u->offset;
        if (n > IMG_BLOCK)
            n = IMG_BLOCK;
        strbuf *p = packet(u, SSH_FXP_WRITE);
        put_string(p, u->handle, u->handle_len);
        put_uint64(p, u->offset);
        put_string(p, u->png->u + u->offset, n);
        u->offset += n;
        u->pending[i] = u->serial;
        u->outstanding++;
        transmit(u, p);
    }
    if (!u->outstanding) {
        u->state = IMG_CLOSING;
        strbuf *p = packet(u, SSH_FXP_CLOSE);
        put_string(p, u->handle, u->handle_len);
        transmit(u, p);
    }
}

static void reply(ImageUpload *u)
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
        strbuf *p = packet(u, SSH_FXP_OPEN);
        put_stringz(p, u->path);
        put_uint32(p, SSH_FXF_WRITE | SSH_FXF_CREAT | SSH_FXF_EXCL);
        put_uint32(p, SSH_FILEXFER_ATTR_PERMISSIONS);
        put_uint32(p, 0600);
        u->state = IMG_HANDLE;
        transmit(u, p);
        return;
    }
    if (u->state == IMG_HANDLE && id == u->serial) {
        if (type == SSH_FXP_STATUS) {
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
        write_more(u);
        return;
    }
    if (type != SSH_FXP_STATUS)
        goto invalid;
    uint32_t status = get_uint32(src);
    if (get_err(src))
        goto invalid;
    if (status != SSH_FX_OK) {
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
    ImageUpload *u = upload(chan);
    const unsigned char *in = data;
    if (err)
        return 0;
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

static void opened(Channel *chan)
{
    ImageUpload *u = upload(chan);
    if (u->state == IMG_FINISHED)
        return;
    u->state = IMG_SUBSYSTEM;
    if (!sshfwd_start_subsystem(u->sc, true, "sftp"))
        stop_upload(u, "Cannot start SFTP.");
}

static void refused(Channel *chan, const char *msg)
{
    finish(upload(chan), "The SSH server refused an additional session channel.");
}

static void response(Channel *chan, bool ok)
{
    ImageUpload *u = upload(chan);
    if (u->state != IMG_SUBSYSTEM)
        return;
    if (!ok) {
        stop_upload(u, "This SSH server refused the SFTP subsystem.");
        return;
    }
    u->state = IMG_VERSION;
    transmit(u, packet(u, SSH_FXP_INIT));
}

static void eof(Channel *chan)
{
    stop_upload(upload(chan), "SFTP closed before the image was saved.");
}

static void release_channel(Channel *chan)
{
    ImageUpload *u = upload(chan);
    finish(u, "The SSH connection closed during upload.");
    strbuf_free(u->rx);
    sfree(u);
}

static void wanted(Channel *chan, bool on) { /* bounded by IMG_WINDOW */ }
static char *log_close(Channel *chan) { return dupstr("Image SFTP channel closed"); }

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

void image_channel_start(ConnectionLayer *cl, strbuf *png, ImageResult cb, void *ctx)
{
    ImageUpload *u = snew(ImageUpload);
    memset(u, 0, sizeof(*u));
    u->chan.vt = &image_vt;
    u->png = png;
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
