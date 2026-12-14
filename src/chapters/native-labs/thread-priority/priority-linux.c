#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <limits.h>
#include <pthread.h>
#include <sched.h>
#include <semaphore.h>
#include <stdarg.h>
#include <stdatomic.h>
#include <stdbool.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/prctl.h>
#include <sys/resource.h>
#include <time.h>
#include <unistd.h>

struct worker {
    char name[16];
    int nice_value;
    int cpu;
    pid_t tid;
    sem_t initialized;
    sem_t start;
    sem_t finish;
};

static int markers;
static atomic_bool stop_low;
static const char *trace_directory;

static void fail(const char *message)
{
    perror(message);
    exit(EXIT_FAILURE);
}

static void require(bool condition, const char *message)
{
    if (!condition) {
        fprintf(stderr, "%s\n", message);
        exit(EXIT_FAILURE);
    }
}

static void check_thread(int error, const char *message)
{
    if (error != 0) {
        errno = error;
        fail(message);
    }
}

static void gate_wait(sem_t *gate)
{
    struct timespec limit;
    if (clock_gettime(CLOCK_REALTIME, &limit) != 0) fail("clock_gettime");
    limit.tv_sec += 10;
    while (sem_timedwait(gate, &limit) != 0) {
        if (errno != EINTR) fail("sem_timedwait");
    }
}

static void signal_gate(sem_t *gate)
{
    if (sem_post(gate) != 0) fail("sem_post");
}

static void pin(int cpu)
{
    cpu_set_t mask;
    CPU_ZERO(&mask);
    CPU_SET(cpu, &mask);
    check_thread(pthread_setaffinity_np(pthread_self(), sizeof(mask), &mask), "pthread_setaffinity_np");
}

static long long milliseconds(void)
{
    struct timespec now;
    if (clock_gettime(CLOCK_MONOTONIC, &now) != 0) fail("clock_gettime");
    return now.tv_sec * 1000LL + now.tv_nsec / 1000000;
}

static void pause_ms(long ms)
{
    struct timespec delay = { .tv_sec = ms / 1000, .tv_nsec = (ms % 1000) * 1000000 };
    while (nanosleep(&delay, &delay) != 0) {
        if (errno != EINTR) fail("nanosleep");
    }
}

static void mark(const char *phase, const struct worker *w)
{
    char line[150];
    int n = snprintf(line, sizeof(line), "book_priority %s name=%s tid=%d nice=%d cpu=%d",
        phase, w->name, w->tid, w->nice_value, w->cpu);
    require(n > 0 && (size_t)n < sizeof(line), "Marker overflow.");
    if (write(markers, line, (size_t)n) != n) fail("trace_marker");
}

static void set_trace(const char *relative, const char *setting)
{
    char path[PATH_MAX];
    int n = snprintf(path, sizeof(path), "%s/%s", trace_directory, relative);
    require(n > 0 && (size_t)n < sizeof(path), "Trace path overflow.");
    FILE *file = fopen(path, "w");
    if (!file) fail(path);
    bool written = fprintf(file, "%s\n", setting) >= 0;
    if (fclose(file) != 0 || !written) fail(path);
}

static void *worker_main(void *state)
{
    struct worker *w = state;
    if (prctl(PR_SET_NAME, w->name, 0UL, 0UL, 0UL) != 0) fail("prctl");
    pin(w->cpu);
    if (setpriority(PRIO_PROCESS, 0, w->nice_value) != 0) fail("setpriority");
    w->tid = gettid();
    require(getpriority(PRIO_PROCESS, 0) == w->nice_value, "Unexpected nice value.");
    signal_gate(&w->initialized);

    gate_wait(&w->start);
    mark("run", w);
    long long until = milliseconds() + (w->nice_value == 0 ? 55 : 3000);
    if (w->nice_value == 0) {
        while (milliseconds() < until) { }
    } else {
        while (!atomic_load(&stop_low) && milliseconds() < until) { }
    }
    mark("park", w);
    gate_wait(&w->finish);
    return NULL;
}

static void initialize(struct worker *w, int nice_value, int cpu, char role)
{
    snprintf(w->name, sizeof(w->name), "bp%c%x", role, (unsigned)getpid());
    w->nice_value = nice_value;
    w->cpu = cpu;
    if (sem_init(&w->initialized, 0, 0) || sem_init(&w->start, 0, 0) || sem_init(&w->finish, 0, 0))
        fail("sem_init");
}

int main(int argc, char **argv)
{
    require(argc == 2, "Usage: priority-linux TRACEFS_INSTANCE");
    trace_directory = argv[1];
    require(sched_getscheduler(0) == SCHED_OTHER && getpriority(PRIO_PROCESS, 0) == 0,
        "Start the lab under SCHED_OTHER with nice 0.");
    cpu_set_t allowed;
    if (sched_getaffinity(0, sizeof(allowed), &allowed) != 0) fail("sched_getaffinity");
    int worker_cpu = -1, controller_cpu = -1;
    for (int cpu = 0; cpu < CPU_SETSIZE; cpu++) {
        if (!CPU_ISSET(cpu, &allowed)) continue;
        if (worker_cpu == -1) worker_cpu = cpu;
        else { controller_cpu = cpu; break; }
    }
    require(controller_cpu >= 0, "The lab needs two allowed logical CPUs.");
    pin(controller_cpu);
    char marker_path[PATH_MAX];
    int n = snprintf(marker_path, sizeof(marker_path), "%s/trace_marker", trace_directory);
    require(n > 0 && (size_t)n < sizeof(marker_path), "Marker path overflow.");
    markers = open(marker_path, O_WRONLY | O_CLOEXEC);
    if (markers == -1) fail("trace_marker");

    struct worker low, high;
    initialize(&low, 10, worker_cpu, 'l');
    initialize(&high, 0, worker_cpu, 'h');
    char filter[224];
    snprintf(filter, sizeof(filter),
        "prev_comm == \"%s\" || next_comm == \"%s\" || prev_comm == \"%s\" || next_comm == \"%s\"",
        low.name, low.name, high.name, high.name);
    set_trace("events/sched/sched_switch/filter", filter);
    snprintf(filter, sizeof(filter), "comm == \"%s\" || comm == \"%s\"", low.name, high.name);
    set_trace("events/sched/sched_wakeup/filter", filter);
    set_trace("events/sched/sched_switch/enable", "1");
    set_trace("events/sched/sched_wakeup/enable", "1");
    set_trace("tracing_on", "1");

    pthread_t first, second;
    check_thread(pthread_create(&first, NULL, worker_main, &low), "create low");
    check_thread(pthread_create(&second, NULL, worker_main, &high), "create high");
    gate_wait(&low.initialized);
    gate_wait(&high.initialized);
    mark("identity-low", &low);
    mark("identity-high", &high);
    signal_gate(&low.start);
    pause_ms(60);
    mark("open-high", &high);
    signal_gate(&high.start);
    pause_ms(350);
    atomic_store(&stop_low, true);
    pause_ms(50);
    mark("cleanup", &high);
    signal_gate(&high.finish);
    signal_gate(&low.finish);
    check_thread(pthread_join(first, NULL), "join low");
    check_thread(pthread_join(second, NULL), "join high");
    set_trace("tracing_on", "0");
    printf("SCHED_OTHER; worker CPU %d; controller CPU %d; L TID %d nice +10; H TID %d nice 0\n",
        worker_cpu, controller_cpu, low.tid, high.tid);
    close(markers);
    sem_destroy(&low.initialized); sem_destroy(&low.start); sem_destroy(&low.finish);
    sem_destroy(&high.initialized); sem_destroy(&high.start); sem_destroy(&high.finish);
    return EXIT_SUCCESS;
}
