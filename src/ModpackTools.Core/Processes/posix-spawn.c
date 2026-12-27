#define _POSIX_C_SOURCE 200809L
#include <fcntl.h>
#include <spawn.h>
#include <stddef.h>

#ifdef __APPLE__
#include <crt_externs.h>
#define PROCESS_ENVIRONMENT (*_NSGetEnviron())
#else
extern char **environ;
#define PROCESS_ENVIRONMENT environ
#endif

int ModpackTools_SpawnDetached(const char *executable, char *const arguments[], pid_t *pid)
{
    posix_spawn_file_actions_t files;
    int error = posix_spawn_file_actions_init(&files);
    if (error != 0)
        return error;

    error = posix_spawn_file_actions_addopen(&files, 0, "/dev/null", O_RDONLY, 0);
    if (error == 0)
        error = posix_spawn_file_actions_addopen(&files, 1, "/dev/null", O_WRONLY, 0);
    if (error == 0)
        error = posix_spawn_file_actions_adddup2(&files, 1, 2);
    if (error == 0)
        error = posix_spawn(pid, executable, &files, NULL, arguments, PROCESS_ENVIRONMENT);

    posix_spawn_file_actions_destroy(&files);
    return error;
}
