#define _POSIX_C_SOURCE 200809L
#if defined(__APPLE__)
#define _DARWIN_C_SOURCE
#include <sys/param.h>
#endif

#include <errno.h>
#include <fcntl.h>
#include <sys/stat.h>

/* The caller owns a directory descriptor and supplies a leaf name. Keeping
   openat's optional argument in C uses the correct variadic ABI on arm64. */
int ModpackTools_CreateExclusiveAt(int directory, const char* leaf)
{
    return openat(directory, leaf, O_CREAT | O_EXCL | O_RDWR | O_NOFOLLOW | O_CLOEXEC,
                  S_IRUSR | S_IWUSR);
}

int ModpackTools_GetDirectoryPath(int directory, char* path, int capacity)
{
#if defined(__APPLE__)
    if (capacity >= MAXPATHLEN)
        return fcntl(directory, F_GETPATH, path);
    errno = EINVAL;
#else
    (void)directory;
    (void)path;
    (void)capacity;
    errno = ENOTSUP;
#endif
    return -1;
}
