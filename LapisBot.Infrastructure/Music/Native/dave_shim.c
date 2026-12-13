#define _GNU_SOURCE

#include <dlfcn.h>
#include <pthread.h>
#include <stddef.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

#define MAX_SESSIONS 64
#define MAX_KNOWN_USERS 256
#define MAX_RECOGNIZED_USERS 512
#define ID_BUF_SIZE 24

typedef struct {
    void* session;
    char self_id[ID_BUF_SIZE];
} SessionEntry;

typedef void (*DaveSessionInitFn)(void*, uint16_t, uint64_t, const char*);
typedef void (*DaveSessionDestroyFn)(void*);
typedef void (*DaveSessionProcessProposalsFn)(void*, const uint8_t*, size_t, const char**, size_t, uint8_t**, size_t*);
typedef void* (*DaveSessionProcessWelcomeFn)(void*, const uint8_t*, size_t, const char**, size_t);

static pthread_mutex_t g_mutex = PTHREAD_MUTEX_INITIALIZER;
static SessionEntry g_sessions[MAX_SESSIONS];
static char g_known_users[MAX_KNOWN_USERS][ID_BUF_SIZE];
static size_t g_known_count = 0;

static void* g_real_lib = NULL;
static DaveSessionInitFn g_real_init = NULL;
static DaveSessionDestroyFn g_real_destroy = NULL;
static DaveSessionProcessProposalsFn g_real_process_proposals = NULL;
static DaveSessionProcessWelcomeFn g_real_process_welcome = NULL;

static int is_ascii_digit(char c)
{
    return c >= '0' && c <= '9';
}

static int extract_digits(const char* raw, char out[ID_BUF_SIZE])
{
    if (raw == NULL)
    {
        out[0] = '\0';
        return 0;
    }

    size_t len = 0;
    int is_utf16le = is_ascii_digit(raw[0]) && raw[1] == '\0'
                     && is_ascii_digit(raw[2]) && raw[3] == '\0';

    if (is_utf16le)
    {
        while (len < 20)
        {
            char lo = raw[len * 2];
            char hi = raw[len * 2 + 1];
            if (hi != '\0' || !is_ascii_digit(lo))
            {
                break;
            }
            out[len++] = lo;
        }
    }
    else
    {
        while (len < 20 && is_ascii_digit(raw[len]))
        {
            out[len] = raw[len];
            len++;
        }
    }

    out[len] = '\0';
    return len >= 15 && len <= 20;
}

static void ensure_real_lib_loaded_locked(void)
{
    if (g_real_lib != NULL)
    {
        return;
    }

    g_real_lib = dlopen("/usr/local/lib/libdave_real.so", RTLD_NOW | RTLD_LOCAL);
    if (g_real_lib == NULL)
    {
        g_real_lib = dlopen("libdave_real.so", RTLD_NOW | RTLD_LOCAL);
    }

    if (g_real_lib == NULL)
    {
        return;
    }

    g_real_init = (DaveSessionInitFn)dlsym(g_real_lib, "daveSessionInit");
    g_real_destroy = (DaveSessionDestroyFn)dlsym(g_real_lib, "daveSessionDestroy");
    g_real_process_proposals = (DaveSessionProcessProposalsFn)dlsym(g_real_lib, "daveSessionProcessProposals");
    g_real_process_welcome = (DaveSessionProcessWelcomeFn)dlsym(g_real_lib, "daveSessionProcessWelcome");
}

static int contains_id(char ids_buf[MAX_RECOGNIZED_USERS][ID_BUF_SIZE], size_t count, const char* id)
{
    for (size_t i = 0; i < count; i++)
    {
        if (strcmp(ids_buf[i], id) == 0)
        {
            return 1;
        }
    }
    return 0;
}

static int has_exact_prefix_match(char ids_buf[MAX_RECOGNIZED_USERS][ID_BUF_SIZE], size_t exact_count, const char* cand)
{
    size_t cand_len = strlen(cand);
    for (size_t i = 0; i < exact_count; i++)
    {
        size_t exact_len = strlen(ids_buf[i]);
        if (exact_len > 0 && exact_len <= cand_len && strncmp(cand, ids_buf[i], exact_len) == 0)
        {
            return 1;
        }
    }
    return 0;
}

static size_t build_recognized_user_ids_locked(
    void* session,
    const char** raw_ids,
    size_t raw_count,
    char ids_buf[MAX_RECOGNIZED_USERS][ID_BUF_SIZE],
    const char* ptrs[MAX_RECOGNIZED_USERS])
{
    size_t count = 0;

    if (session != NULL)
    {
        for (size_t i = 0; i < MAX_SESSIONS; i++)
        {
            if (g_sessions[i].session == session && g_sessions[i].self_id[0] != '\0')
            {
                if (count < MAX_RECOGNIZED_USERS)
                {
                    strncpy(ids_buf[count], g_sessions[i].self_id, ID_BUF_SIZE - 1);
                    ids_buf[count][ID_BUF_SIZE - 1] = '\0';
                    ptrs[count] = ids_buf[count];
                    count++;
                }
                break;
            }
        }
    }

    for (size_t i = 0; i < g_known_count && count < MAX_RECOGNIZED_USERS; i++)
    {
        if (g_known_users[i][0] != '\0' && !contains_id(ids_buf, count, g_known_users[i]))
        {
            strncpy(ids_buf[count], g_known_users[i], ID_BUF_SIZE - 1);
            ids_buf[count][ID_BUF_SIZE - 1] = '\0';
            ptrs[count] = ids_buf[count];
            count++;
        }
    }

    size_t exact_count = count;

    if (raw_ids != NULL)
    {
        for (size_t i = 0; i < raw_count && count < MAX_RECOGNIZED_USERS; i++)
        {
            char cand[ID_BUF_SIZE];
            if (!extract_digits(raw_ids[i], cand))
            {
                continue;
            }

            if (contains_id(ids_buf, count, cand) || has_exact_prefix_match(ids_buf, exact_count, cand))
            {
                continue;
            }

            strncpy(ids_buf[count], cand, ID_BUF_SIZE - 1);
            ids_buf[count][ID_BUF_SIZE - 1] = '\0';
            ptrs[count] = ids_buf[count];
            count++;
        }
    }

    return count;
}

void lapisDaveSetKnownUsers(const char* csvUserIds)
{
    pthread_mutex_lock(&g_mutex);
    g_known_count = 0;

    if (csvUserIds != NULL)
    {
        const char* p = csvUserIds;
        while (*p != '\0' && g_known_count < MAX_KNOWN_USERS)
        {
            while (*p == ',' || *p == ' ' || *p == '\t')
            {
                p++;
            }

            if (*p == '\0')
            {
                break;
            }

            char cand[ID_BUF_SIZE];
            size_t len = 0;
            while (len < 20 && is_ascii_digit(*p))
            {
                cand[len++] = *p++;
            }
            cand[len] = '\0';

            if (len >= 15 && len <= 20 && (*p == ',' || *p == '\0' || *p == ' ' || *p == '\t'))
            {
                int exists = 0;
                for (size_t i = 0; i < g_known_count; i++)
                {
                    if (strcmp(g_known_users[i], cand) == 0)
                    {
                        exists = 1;
                        break;
                    }
                }

                if (!exists)
                {
                    strncpy(g_known_users[g_known_count], cand, ID_BUF_SIZE - 1);
                    g_known_users[g_known_count][ID_BUF_SIZE - 1] = '\0';
                    g_known_count++;
                }
            }

            while (*p != '\0' && *p != ',')
            {
                p++;
            }
        }
    }

    pthread_mutex_unlock(&g_mutex);
}

void lapisDaveAddKnownUser(const char* userId)
{
    char cand[ID_BUF_SIZE];
    if (!extract_digits(userId, cand))
    {
        return;
    }

    pthread_mutex_lock(&g_mutex);

    for (size_t i = 0; i < g_known_count; i++)
    {
        if (strcmp(g_known_users[i], cand) == 0)
        {
            pthread_mutex_unlock(&g_mutex);
            return;
        }
    }

    if (g_known_count < MAX_KNOWN_USERS)
    {
        strncpy(g_known_users[g_known_count], cand, ID_BUF_SIZE - 1);
        g_known_users[g_known_count][ID_BUF_SIZE - 1] = '\0';
        g_known_count++;
    }
    else
    {
        memmove(&g_known_users[0], &g_known_users[1], (MAX_KNOWN_USERS - 1) * ID_BUF_SIZE);
        strncpy(g_known_users[MAX_KNOWN_USERS - 1], cand, ID_BUF_SIZE - 1);
        g_known_users[MAX_KNOWN_USERS - 1][ID_BUF_SIZE - 1] = '\0';
    }

    pthread_mutex_unlock(&g_mutex);
}

void daveSessionInit(void* session, uint16_t version, uint64_t groupId, const char* selfUserId)
{
    char clean_self[ID_BUF_SIZE];
    int has_clean_self = extract_digits(selfUserId, clean_self);

    pthread_mutex_lock(&g_mutex);
    ensure_real_lib_loaded_locked();
    DaveSessionInitFn real_fn = g_real_init;

    if (session != NULL && has_clean_self)
    {
        int free_idx = -1;
        int found_idx = -1;
        for (size_t i = 0; i < MAX_SESSIONS; i++)
        {
            if (g_sessions[i].session == session)
            {
                found_idx = (int)i;
                break;
            }
            if (free_idx < 0 && g_sessions[i].session == NULL)
            {
                free_idx = (int)i;
            }
        }

        int target = found_idx >= 0 ? found_idx : free_idx;
        if (target >= 0)
        {
            g_sessions[target].session = session;
            strncpy(g_sessions[target].self_id, clean_self, ID_BUF_SIZE - 1);
            g_sessions[target].self_id[ID_BUF_SIZE - 1] = '\0';
        }
    }

    pthread_mutex_unlock(&g_mutex);

    if (real_fn != NULL)
    {
        real_fn(session, version, groupId, has_clean_self ? clean_self : selfUserId);
    }
}

void daveSessionDestroy(void* session)
{
    pthread_mutex_lock(&g_mutex);
    ensure_real_lib_loaded_locked();
    DaveSessionDestroyFn real_fn = g_real_destroy;

    for (size_t i = 0; i < MAX_SESSIONS; i++)
    {
        if (g_sessions[i].session == session)
        {
            g_sessions[i].session = NULL;
            g_sessions[i].self_id[0] = '\0';
            break;
        }
    }

    pthread_mutex_unlock(&g_mutex);

    if (real_fn != NULL)
    {
        real_fn(session);
    }
}

void daveSessionProcessProposals(
    void* session,
    const uint8_t* proposals,
    size_t proposalsLength,
    const char** recognizedUserIds,
    size_t recognizedUserIdsLength,
    uint8_t** commitWelcomeBytes,
    size_t* commitWelcomeBytesLength)
{
    char ids_buf[MAX_RECOGNIZED_USERS][ID_BUF_SIZE];
    const char* ptrs[MAX_RECOGNIZED_USERS];

    pthread_mutex_lock(&g_mutex);
    ensure_real_lib_loaded_locked();
    DaveSessionProcessProposalsFn real_fn = g_real_process_proposals;
    size_t count = build_recognized_user_ids_locked(session, recognizedUserIds, recognizedUserIdsLength, ids_buf, ptrs);
    pthread_mutex_unlock(&g_mutex);

    if (real_fn != NULL)
    {
        real_fn(session, proposals, proposalsLength, ptrs, count, commitWelcomeBytes, commitWelcomeBytesLength);
    }
}

void* daveSessionProcessWelcome(
    void* session,
    const uint8_t* welcome,
    size_t welcomeLength,
    const char** recognizedUserIds,
    size_t recognizedUserIdsLength)
{
    char ids_buf[MAX_RECOGNIZED_USERS][ID_BUF_SIZE];
    const char* ptrs[MAX_RECOGNIZED_USERS];

    pthread_mutex_lock(&g_mutex);
    ensure_real_lib_loaded_locked();
    DaveSessionProcessWelcomeFn real_fn = g_real_process_welcome;
    size_t count = build_recognized_user_ids_locked(session, recognizedUserIds, recognizedUserIdsLength, ids_buf, ptrs);
    pthread_mutex_unlock(&g_mutex);

    if (real_fn == NULL)
    {
        return NULL;
    }

    return real_fn(session, welcome, welcomeLength, ptrs, count);
}
