/* Workstation display-only annotations. No regex or terminal mutation.
 * Input is one row, one ASCII character per screen column. */
static bool ws_word(char c)
{
    return (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') ||
           (c >= 'a' && c <= 'z') || c == '_';
}
static bool ws_match(const char *s, int n, const char *word)
{
    for (int i = 0; i < n; i++) {
        if (!word[i] || s[i] != word[i])
            return false;
    }
    return !word[n];
}
static bool ws_ip(const char *s, int n)
{
    int i = 0;
    for (int k = 0; k < 4; k++) {
        if (k && (i == n || s[i++] != '.')) return false;
        int start = i, v = 0;
        while (i < n && s[i] >= '0' && s[i] <= '9') {
            if (i-start >= 3) return false;
            v = 10*v + s[i++]-'0';
        }
        if (i == start || v > 255) return false;
    }
    return i == n;
}
static void ws_marks(const char *line, int cols, unsigned char *ink,
                     const char *rules)
{
    memset(ink, 0, cols);
    for (int i = 0; i < cols; ) {
        if (!ws_word(line[i]) && line[i]!='/' && line[i]!='.' && line[i]!='~') {
            i++;
            continue;
        }
        int begin = i;
        bool path = false;
        while (i < cols && (ws_word(line[i]) || line[i]=='/' ||
               line[i]=='.' || line[i]=='~' || line[i]=='-')) {
            if (line[i]=='/' && i+1 < cols && line[i+1]!=' ') path=true;
            i++;
        }
        if (path) {
            memset(ink+begin, 14, i-begin);
            continue;
        }
        if (ws_ip(line+begin,i-begin)) {
            memset(ink+begin, 12, i-begin);
            continue;
        }
        for (int k = begin; k < i; ) {
            if (!ws_word(line[k])) { k++; continue; }
            int j=k++;
            while (k < i && ws_word(line[k])) k++;
            int n=k-j;
            if (n > 32) continue;
            const char *s=line+j;
            int colour = 0;
            if (ws_match(s,n,"ERROR") || ws_match(s,n,"FATAL") ||
                ws_match(s,n,"FAILED")) colour = 9;
            else if (ws_match(s,n,"WARN") || ws_match(s,n,"WARNING")) colour = 11;
            else for (const char *p=rules; *p; ) {
                size_t len=strcspn(p,",");
                if (len==(size_t)n && !memcmp(s,p,len)) { colour=13; break; }
                p+=len;
                if (*p) p++;
            }
            if (colour) memset(ink+j, colour, n);
        }
    }
}
