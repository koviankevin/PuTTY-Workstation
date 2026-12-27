/* Workstation's tab launcher supplies a bounded, nearest-target-first
 * route. Never interpret hop names as saved sessions or commands. */
#ifdef _WIN32
static bool ws_route(Conf *conf, int depth)
{
    char name[] = "PW_HOP1", spec[400];
    conf_set_int(conf, CONF_workstation_hop, 0);
    conf_set_int(conf, CONF_proxy_type, PROXY_NONE);
    if (depth > 4)
        return true;
    name[6] = '0' + depth;
    DWORD n = GetEnvironmentVariableA(name, spec, lenof(spec));
    if (!n)
        return true;
    if (n >= lenof(spec))
        return false;
    char *port = strchr(spec, '|');
    if (!port) return false;
    *port++ = '\0';
    char *user = strchr(port, '|');
    if (!user) return false;
    *user++ = '\0';
    char *agent = strchr(user, '|');
    if (!agent) return false;
    *agent++ = '\0';
    if (!*spec || *spec == '-' || strlen(spec)>253 ||
        strspn(spec, "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_.:-") != strlen(spec) ||
        !*port || strlen(port)>5 || strspn(port,"0123456789")!=strlen(port) ||
        atoi(port)<1 || atoi(port)>65535 || strlen(user)>96 ||
        strspn(user,"abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_.-")!=strlen(user) ||
        (strcmp(agent,"0") && strcmp(agent,"1")))
        return false;
    conf_set_int(conf, CONF_proxy_type, PROXY_SSH_TCPIP);
    conf_set_int(conf, CONF_workstation_hop, depth);
    conf_set_int(conf, CONF_proxy_dns, FORCE_ON);
    conf_set_bool(conf, CONF_even_proxy_localhost, true);
    conf_set_str(conf, CONF_proxy_exclude_list, "");
    conf_set_str(conf, CONF_proxy_host, spec);
    conf_set_int(conf, CONF_proxy_port, atoi(port));
    conf_set_str(conf, CONF_proxy_username, user);
    conf_set_str(conf, CONF_proxy_password, "");
    return true;
}
#endif
