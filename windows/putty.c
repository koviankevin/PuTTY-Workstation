#include "putty.h"
#include "storage.h"
#ifdef PUTTY_WORKSTATION
#include "workstation.h"
#include "wsroute.h"

static unsigned ws_pref(const char *name, unsigned fallback, unsigned limit)
{
    char value[16];
    DWORD n = GetEnvironmentVariableA(name, value, sizeof(value));
    if (!n || n >= sizeof(value) || n > 8 || strspn(value, "0123456789") != n)
        return fallback;
    unsigned result = atoi(value);
    return result > limit ? fallback : result;
}

/* The tab host passes only scalar fields. Never reparse one as a PuTTY
 * option or a shell command, or import proxy / command defaults. */
bool workstation_tab;
static void configure_tab(Conf *conf, const char *operation)
{
    CmdlineArgList *a = cmdline_arg_list_from_GetCommandLineW();
    size_t n = 0;
    while (a->args[n]) n++;
    if (n != 6 || strcmp(cmdline_arg_to_str(a->args[0]), operation))
        cmdline_error("Invalid workspace request");
    const char *host = cmdline_arg_to_str(a->args[1]);
    const char *port = cmdline_arg_to_str(a->args[2]);
    const char *user = cmdline_arg_to_str(a->args[3]);
    const char *paste = cmdline_arg_to_str(a->args[4]);
    const char *launch = cmdline_arg_to_str(a->args[5]);
    const char *letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ"
        "abcdefghijklmnopqrstuvwxyz0123456789._-";
    if (!*host || *host == '-' || strlen(host) > 253 ||
        strspn(host, "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz"
                    "0123456789.:-_") != strlen(host) ||
        strlen(user) > 96 || strspn(user, letters) != strlen(user) ||
        !*port || strlen(port) > 5 || strspn(port, "0123456789") != strlen(port) ||
        atoi(port) < 1 || atoi(port) > 65535 ||
        strlen(paste) != 1 || !strchr("012", *paste) ||
        strlen(launch) != 1 || !strchr("01234567", *launch))
        cmdline_error("Invalid workspace connection parameters");

    load_open_settings(NULL, conf);
    conf_set_int(conf, CONF_protocol, PROT_SSH);
    conf_set_int(conf, CONF_sshprot, 3);
    conf_set_str(conf, CONF_host, host);
    conf_set_int(conf, CONF_port, atoi(port));
    conf_set_str(conf, CONF_username, user);
    conf_set_int(conf, CONF_workstation_paste, *paste - '0');
    conf_set_int(conf, CONF_logtype, LGTYP_NONE);
    conf_set_bool(conf, CONF_agentfwd, false);
    conf_set_bool(conf, CONF_mouse_override, true);
    if (GetEnvironmentVariableA("PW_RETRY", NULL, 0)) {
        conf_set_bool(conf, CONF_tcp_keepalives, true);
        conf_set_int(conf, CONF_ping_interval, 20);
    }
    conf_set_bool(conf, CONF_ssh_connection_sharing, false);
    conf_set_bool(conf, CONF_no_remote_resize, true);
    conf_set_bool(conf, CONF_no_remote_wintitle, true);
    conf_set_bool(conf, CONF_sunken_edge, false);
    conf_set_int(conf, CONF_sharrow_type, ws_pref("PW_LEGACY_ARROWS", 0, 1)
                 ? SHARROW_APPLICATION : SHARROW_BITMAP);
    conf_set_str(conf, CONF_line_codepage, "UTF-8");
    conf_set_int(conf, CONF_window_border, 10);
    conf_set_bool(conf, CONF_tryagent, ws_pref("PW_AGENT", 1, 1) != 0);
    wchar_t path[1024];
    DWORD nkey = GetEnvironmentVariableW(L"PW_KEY", path, lenof(path));
    if (nkey && nkey < lenof(path)) {
        Filename *key = filename_from_wstr(path);
        conf_set_filename(conf, CONF_keyfile, key);
        filename_free(key);
    }
    const char *fonts[] = {"Consolas", "Cascadia Mono", "Lucida Console", "Courier New"};
    unsigned size = ws_pref("PW_SIZE", 12, 32);
    FontSpec *font = fontspec_new(fonts[ws_pref("PW_FONT", 0, 3)], false,
                                  size < 8 ? 12 : size, DEFAULT_CHARSET);
    conf_set_fontspec(conf, CONF_font, font);
    fontspec_free(font);
    const int colours[][3] = {
        {221,230,241}, {247,250,255}, {15,20,29},
        {23,32,45}, {14,30,31}, {93,222,188}
    };
    for (size_t i = 0; i < lenof(colours); i++)
        for (int j = 0; j < 3; j++)
            conf_set_int_int(conf, CONF_colours, (int)i*3+j, colours[i][j]);
    const int palettes[][6] = {
        {0}, {0x242c37,0x0a1520,0xf8f9fb,0xe7ecf4,0xffffff,0x00755e},
        {0xb5fac7,0xd6ffe4,0x061a12,0x123126,0x051810,0x60ff93},
        {0xf3dcb1,0xffedce,0x201b19,0x332b26,0x1a1614,0xf4b564},
        {0xf1f5f9,0xffffff,0x000000,0x171717,0x000000,0xffda47},
        {0xc5d4ec,0xe7efff,0x18233a,0x243553,0x14213c,0x91c9ff}
    };
    unsigned theme = ws_pref("PW_THEME", 0, 5);
    if (theme)
        for (int i = 0; i < 6; i++)
            for (int j = 0; j < 3; j++)
                conf_set_int_int(conf, CONF_colours, i*3+j,
                                 (palettes[theme][i] >> (16-8*j)) & 255);
    cmdline_arg_list_free(a);
    if (strcmp(operation, "-ws"))
        return;
    prepare_session(conf);
    if (!ws_route(conf, 1))
        cmdline_error("Invalid SSH jump route");
    workstation_tab = true;
}

/* The opaque ID is the same escaped name used by Windows storage.
 * A deleted session must not silently become Default Settings. */
static char *load_tab_profile(Conf *conf, const char *id)
{
    for (const char *p = id; *p; p++) {
        if (*p == '%') {
            if (strspn(p+1, "0123456789ABCDEF") < 2)
                cleanup_exit(1);
            p += 2;
        }
    }
    strbuf *name = strbuf_new(), *roundtrip = strbuf_new();
    unescape_registry_key(id, name);
    escape_registry_key(name->s, roundtrip);
    if (!name->len || _stricmp(name->s, "Default Settings") == 0 ||
        strcmp(roundtrip->s, id))
        cleanup_exit(1);
    strbuf_free(roundtrip);
    if (!conf)
        return strbuf_to_str(name);
    settings_r *key = open_settings_r(name->s);
    if (!key)
        cleanup_exit(1);
    load_open_settings(key, conf);
    close_settings_r(key);
    if (conf_get_int(conf, CONF_protocol) != PROT_SSH || !conf_launchable(conf))
        cleanup_exit(1);
    return strbuf_to_str(name);
}

static void embed_tab(Conf *conf)
{
    prepare_session(conf);
    conf_set_bool(conf, CONF_no_remote_resize, true);
    conf_set_bool(conf, CONF_sunken_edge, false);
    workstation_tab = true;
}
#endif

extern bool sesslist_demo_mode;
extern Filename *dialog_box_demo_screenshot_filename;
static strbuf *demo_terminal_data = NULL;
static Filename *terminal_demo_screenshot_filename;

const unsigned cmdline_tooltype =
    TOOLTYPE_HOST_ARG |
    TOOLTYPE_PORT_ARG |
    TOOLTYPE_NO_VERBOSE_OPTION;

void gui_term_process_cmdline(Conf *conf, char *cmdline)
{
    char *p;
    bool special_launchable_argument = false;
    bool demo_config_box = false;

    settings_set_default_protocol(be_default_protocol);
    /* Find the appropriate default port. */
    {
        const struct BackendVtable *vt =
            backend_vt_from_proto(be_default_protocol);
        settings_set_default_port(0); /* illegal */
        if (vt)
            settings_set_default_port(vt->default_port);
    }
    conf_set_int(conf, CONF_logtype, LGTYP_NONE);

#ifdef PUTTY_WORKSTATION
    bool save = !strncmp(cmdline, "--ws-save ", 10);
    bool edit = !strncmp(cmdline, "--ws-edit ", 10);
    bool replay = !strcmp(cmdline, "--ws-profile");
    if (save || edit || replay || !strcmp(cmdline, "--ws-config")) {
        HANDLE input = GetStdHandle(STD_INPUT_HANDLE);
        HANDLE output = GetStdHandle(STD_OUTPUT_HANDLE);
        if (GetFileType(input) != FILE_TYPE_PIPE ||
            GetFileType(output) != FILE_TYPE_PIPE)
            cleanup_exit(1);
        SetHandleInformation(input, HANDLE_FLAG_INHERIT, 0);
        SetHandleInformation(output, HANDLE_FLAG_INHERIT, 0);

        char id[256], *initial = NULL;
        DWORD n = GetEnvironmentVariableA("PW_PROFILE", id, sizeof(id));
        if (n >= sizeof(id) || ((replay || save) && !n))
            cleanup_exit(1);
        if (save) {
            configure_tab(conf, "--ws-save");
            char *name = load_tab_profile(NULL, id);
            settings_w *key = create_new_session_settings(name);
            sfree(name);
            if (!key)
                cleanup_exit(1);
            save_open_settings(key, conf);
            close_settings_w(key);
            cleanup_exit(0);
        }
        if (n)
            initial = load_tab_profile(conf, id);
        else if (edit)
            configure_tab(conf, "--ws-edit");
        else
            do_defaults(NULL, conf);

        if (replay) {
            sfree(initial);
            embed_tab(conf);
            /* Recheck the displayed destination in this process before
             * starting a backend, including user@host normalization. */
            char expected[400];
            n = GetEnvironmentVariableA("PW_ENDPOINT", expected, sizeof(expected));
            char *actual = dupprintf("%s|%d|%s", conf_get_str(conf, CONF_host),
                                     conf_get_int(conf, CONF_port),
                                     conf_get_str_ambi(conf, CONF_username, NULL));
            if (!n || n >= sizeof(expected) || strcmp(expected, actual))
                cleanup_exit(1);
            sfree(actual);
            int paste = conf_get_int(conf, CONF_workstation_paste);
            conf_set_int(conf, CONF_workstation_paste,
                         paste < 0 || paste > 2 ? 1 :
                         min((unsigned)paste, ws_pref("PW_PASTE_MAX", 1, 2)));
            return;
        }

        config_track_session(initial ? initial : "", conf);
        sfree(initial);
        bool launch = do_config(conf);
        char *session = config_finish_session(conf);
        if (!launch)
            cleanup_exit(0);
        embed_tab(conf);
        int proto = conf_get_int(conf, CONF_protocol);
        const char *host = conf_get_str(conf, proto == PROT_SERIAL ?
                                        CONF_serline : CONF_host);
        const char *at = strrchr(host, '@');
        if (at) host = at + 1;
        /* Display data and a reference only. Never export Conf to WPF. */
        unsigned char data[617] = {'P','W','C',2};
        data[4] = proto == PROT_SSH;
        data[5] = conf_get_int(conf, CONF_workstation_paste);
        PUT_32BIT_MSB_FIRST(data + 6, conf_get_int(conf, CONF_port));
        memcpy(data + 10, host, min(strlen(host), 253));
        if (session && *session && proto == PROT_SSH) {
            strbuf *escaped = strbuf_new();
            escape_registry_key(session, escaped);
            const char *username = conf_get_str_ambi(conf, CONF_username, NULL);
            if (escaped->len < sizeof(id) && strlen(username) <= 96) {
                memcpy(data + 264, escaped->s, escaped->len);
                memcpy(data + 520, username, strlen(username));
            }
            strbuf_free(escaped);
        }
        sfree(session);
        DWORD sent;
        if (!WriteFile(output, data, sizeof(data), &sent, NULL) ||
            sent != sizeof(data))
            cleanup_exit(1);
        return;
    }
    if (!strncmp(cmdline, "-ws ", 4)) {
        configure_tab(conf, "-ws");
        return;
    }
#endif
    do_defaults(NULL, conf);

    p = handle_restrict_acl_cmdline_prefix(cmdline);

    if (handle_special_sessionname_cmdline(p, conf)) {
        if (!conf_launchable(conf) && !do_config(conf)) {
            cleanup_exit(0);
        }
        special_launchable_argument = true;
    } else if (handle_special_filemapping_cmdline(p, conf)) {
        special_launchable_argument = true;
    } else if (!*p) {
        /* Do-nothing case for an empty command line - or rather,
         * for a command line that's empty _after_ we strip off
         * the &R prefix. */
    } else {
        /*
         * Otherwise, break up the command line and deal with
         * it sensibly.
         */
        CmdlineArgList *arglist = cmdline_arg_list_from_GetCommandLineW();
        size_t arglistpos = 0;
        while (arglist->args[arglistpos]) {
            CmdlineArg *arg = arglist->args[arglistpos++];
            CmdlineArg *nextarg = arglist->args[arglistpos];
            const char *p = cmdline_arg_to_str(arg);
            int ret = cmdline_process_param(arg, nextarg, 1, conf);
            if (ret == -2) {
                cmdline_error("option \"%s\" requires an argument", p);
            } else if (ret == 2) {
                arglistpos++;          /* skip next argument */
            } else if (ret == 1) {
                continue;          /* nothing further needs doing */
            } else if (!strcmp(p, "-cleanup")) {
                /*
                 * `putty -cleanup'. Remove all registry
                 * entries associated with PuTTY, and also find
                 * and delete the random seed file.
                 */
                char *s1, *s2;
                s1 = dupprintf("This procedure will remove ALL Registry entries\n"
                               "associated with %s, and will also remove\n"
                               "the random seed file. (This only affects the\n"
                               "currently logged-in user.)\n"
                               "\n"
                               "THIS PROCESS WILL DESTROY YOUR SAVED SESSIONS.\n"
                               "Are you really sure you want to continue?",
                               appname);
                s2 = dupprintf("%s Warning", appname);
                if (message_box(NULL, s1, s2,
                                MB_YESNO | MB_ICONWARNING | MB_DEFBUTTON2,
                                false, HELPCTXID(option_cleanup)) == IDYES) {
                    cleanup_all();
                }
                sfree(s1);
                sfree(s2);
                exit(0);
            } else if (!strcmp(p, "-pgpfp")) {
                pgp_fingerprints_msgbox(NULL);
                exit(0);
            } else if (has_ca_config_box &&
                       (!strcmp(p, "-host-ca") || !strcmp(p, "--host-ca") ||
                        !strcmp(p, "-host_ca") || !strcmp(p, "--host_ca"))) {
                show_ca_config_box(NULL);
                exit(0);
            } else if (!strcmp(p, "-demo-config-box")) {
                if (!arglist->args[arglistpos]) {
                    cmdline_error("%s expects an output filename", p);
                } else {
                    demo_config_box = true;
                    dialog_box_demo_screenshot_filename =
                        cmdline_arg_to_filename(arglist->args[arglistpos++]);
                }
            } else if (!strcmp(p, "-demo-terminal")) {
                if (!arglist->args[arglistpos] ||
                    !arglist->args[arglistpos+1]) {
                    cmdline_error("%s expects input and output filenames", p);
                } else {
                    const char *infile =
                        cmdline_arg_to_str(arglist->args[arglistpos++]);
                    terminal_demo_screenshot_filename =
                        cmdline_arg_to_filename(arglist->args[arglistpos++]);
                    FILE *fp = fopen(infile, "rb");
                    if (!fp)
                        cmdline_error("can't open input file '%s'", infile);
                    demo_terminal_data = strbuf_new();
                    char buf[4096];
                    int retd;
                    while ((retd = fread(buf, 1, sizeof(buf), fp)) > 0)
                        put_data(demo_terminal_data, buf, retd);
                    fclose(fp);
                }
            } else if (*p != '-') {
                cmdline_error("unexpected argument \"%s\"", p);
            } else {
                cmdline_error("unknown option \"%s\"", p);
            }
        }
    }

    cmdline_run_saved(conf);

    if (demo_config_box) {
        sesslist_demo_mode = true;
        load_open_settings(NULL, conf);
        conf_set_str(conf, CONF_host, "demo-server.example.com");
        do_config(conf);
        cleanup_exit(0);
    } else if (demo_terminal_data) {
        /* Ensure conf will cause an immediate session launch */
        load_open_settings(NULL, conf);
        conf_set_str(conf, CONF_host, "demo-server.example.com");
        conf_set_int(conf, CONF_close_on_exit, FORCE_OFF);
    } else {
        /*
         * Bring up the config dialog if the command line hasn't
         * (explicitly) specified a launchable configuration.
         */
        if (!(special_launchable_argument || cmdline_host_ok(conf))) {
            if (!do_config(conf))
                cleanup_exit(0);
        }
    }

    prepare_session(conf);
}

const struct BackendVtable *backend_vt_from_conf(Conf *conf)
{
    if (demo_terminal_data) {
        return &null_backend;
    }

    /*
     * Select protocol. This is farmed out into a table in a
     * separate file to enable an ssh-free variant.
     */
    const struct BackendVtable *vt = backend_vt_from_proto(
        conf_get_int(conf, CONF_protocol));
    if (!vt) {
        char *str = dupprintf("%s Internal Error", appname);
        MessageBox(NULL, "Unsupported protocol number found",
                   str, MB_OK | MB_ICONEXCLAMATION);
        sfree(str);
        cleanup_exit(1);
    }
    return vt;
}

const wchar_t *get_app_user_model_id(void)
{
    return L"SimonTatham.PuTTY";
}

static void demo_terminal_screenshot(void *ctx, unsigned long now)
{
    HWND hwnd = (HWND)ctx;
    char *err = save_screenshot(hwnd, terminal_demo_screenshot_filename);
    if (err) {
        MessageBox(hwnd, err, "Demo screenshot failure", MB_OK | MB_ICONERROR);
        sfree(err);
    }
    cleanup_exit(0);
}

void gui_terminal_ready(HWND hwnd, Seat *seat, Backend *backend)
{
    if (demo_terminal_data) {
        ptrlen data = ptrlen_from_strbuf(demo_terminal_data);
        seat_stdout(seat, data.ptr, data.len);
        schedule_timer(TICKSPERSEC, demo_terminal_screenshot, (void *)hwnd);
    }
}
