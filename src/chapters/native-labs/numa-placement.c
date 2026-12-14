#define _GNU_SOURCE
#include <dirent.h>
#include <errno.h>
#include <inttypes.h>
#include <sched.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <time.h>
#include <unistd.h>

enum { region_size = 32 * 1024 * 1024, link_spacing = 64, laps = 3 };

struct location {
    int node;
    int cpu;
};

static void fail(const char *operation)
{
    perror(operation);
    exit(EXIT_FAILURE);
}

static int contains_id(const char *list, int id)
{
    while (*list == ' ' || *list == '\t')
        list++;
    while (*list >= '0' && *list <= '9') {
        char *end;
        long first = strtol(list, &end, 10);
        long last = first;
        if (*end == '-')
            last = strtol(end + 1, &end, 10);
        if (id >= first && id <= last)
            return 1;
        if (*end != ',')
            break;
        list = end + 1;
    }
    return 0;
}

static int node_locations(struct location selected[2])
{
    cpu_set_t allowed_cpus;
    if (sched_getaffinity(0, sizeof(allowed_cpus), &allowed_cpus) != 0)
        fail("sched_getaffinity");
    char allowed_mems[4096] = "", line[4096];
    FILE *status = fopen("/proc/self/status", "r");
    if (!status)
        fail("/proc/self/status");
    while (fgets(line, sizeof(line), status))
        if (strncmp(line, "Mems_allowed_list:", 18) == 0)
            strcpy(allowed_mems, line + 18);
    fclose(status);
    if (!allowed_mems[0]) {
        fputs("Cannot find allowed memory nodes.\n", stderr);
        exit(EXIT_FAILURE);
    }
    DIR *nodes = opendir("/sys/devices/system/node");
    if (!nodes)
        fail("/sys/devices/system/node");
    int found = 0;
    struct dirent *entry;
    while ((entry = readdir(nodes))) {
        int node;
        char suffix;
        if (sscanf(entry->d_name, "node%d%c", &node, &suffix) != 1 || !contains_id(allowed_mems, node))
            continue;
        char path[128];
        snprintf(path, sizeof(path), "/sys/devices/system/node/node%d/cpulist", node);
        FILE *list = fopen(path, "r");
        if (!list)
            fail(path);
        int readable = fgets(line, sizeof(line), list) != NULL;
        fclose(list);
        if (!readable)
            continue;
        for (int cpu = 0; cpu < CPU_SETSIZE; cpu++) {
            if (!CPU_ISSET(cpu, &allowed_cpus) || !contains_id(line, cpu))
                continue;
            // Keep the two smallest eligible node IDs for a stable display order.
            struct location choice = {node, cpu};
            if (found == 0) {
                selected[0] = choice;
            } else if (choice.node < selected[0].node) {
                selected[1] = selected[0];
                selected[0] = choice;
            } else if (found == 1 || choice.node < selected[1].node) {
                selected[1] = choice;
            }
            if (found < 2)
                found++;
            break;
        }
    }
    closedir(nodes);
    return found;
}

static void pin(int cpu)
{
    cpu_set_t set;
    CPU_ZERO(&set);
    CPU_SET(cpu, &set);
    if (sched_setaffinity(0, sizeof(set), &set) != 0)
        fail("sched_setaffinity");
}

static unsigned long residency(const void *address, int home_node, const char *label)
{
    FILE *file = fopen("/proc/self/numa_maps", "r");
    if (!file)
        fail("/proc/self/numa_maps");
    char line[16384];
    while (fgets(line, sizeof(line), file)) {
        char *end;
        if (strtoull(line, &end, 16) != (uintptr_t)address || end == line)
            continue;
        while (*end == ' ' || *end == '\t')
            end++;
        int node;
        unsigned long pages, total = 0, local = 0;
        for (char *token = strtok(end, " \t\n"); token; token = strtok(NULL, " \t\n")) {
            if (sscanf(token, "N%d=%lu", &node, &pages) == 2) {
                total += pages;
                if (node == home_node)
                    local = pages;
            }
        }
        fclose(file);
        printf("%s: policy=%s, home N%d=%lu, other=%lu, total=%lu pages\n",
               label, end, home_node, local, total - local, total);
        if (!total) {
            fputs("No resident pages were found for the mapping.\n", stderr);
            exit(EXIT_FAILURE);
        }
        return local;
    }
    fclose(file);
    fputs("The measured mapping was not found in numa_maps.\n", stderr);
    exit(EXIT_FAILURE);
}

static double seconds(void)
{
    struct timespec value;
    if (clock_gettime(CLOCK_MONOTONIC, &value) != 0)
        fail("clock_gettime");
    return value.tv_sec + value.tv_nsec / 1e9;
}

static void chase(const unsigned char *data, uint32_t start, struct location reader, int home)
{
    pin(reader.cpu);
    int before = sched_getcpu();
    uint32_t index = start;
    double t0 = seconds();
    for (size_t i = 0; i < (size_t)laps * (region_size / link_spacing); i++) {
        const volatile uint32_t *link = (const volatile uint32_t *)(data + (size_t)index * link_spacing);
        index = *link;
    }
    double elapsed = seconds() - t0;
    int after = sched_getcpu();
    if (index != start || before != reader.cpu || after != reader.cpu) {
        fputs("Pointer cycle or CPU placement did not match the fixture.\n", stderr);
        exit(EXIT_FAILURE);
    }
    printf("read cpu=%d node=%d (%s): %.3f ms, %" PRIu32 " final index\n",
           reader.cpu, reader.node, reader.node == home ? "local" : "remote", elapsed * 1000, index);
}

int main(void)
{
    struct location nodes[2];
    if (node_locations(nodes) < 2) {
        puts("SKIP: need two allowed memory nodes, each with an allowed CPU.");
        return 77;
    }
    long page_value = sysconf(_SC_PAGESIZE);
    if (page_value <= 0)
        fail("page size");
    size_t page = (size_t)page_value;
    size_t bytes = region_size;
    size_t reservation_size = bytes + 2 * page;
    size_t links = bytes / link_spacing;
    printf("nodes %d(cpu %d), %d(cpu %d); page=%zu B; test mapping=%zu MiB\n",
           nodes[0].node, nodes[0].cpu, nodes[1].node, nodes[1].cpu, page, bytes / (1024 * 1024));
    uint32_t *order = malloc(links * sizeof(*order));
    if (!order)
        fail("allocate permutation");
    for (size_t i = 0; i < links; i++)
        order[i] = (uint32_t)i;
    uint32_t seed = 0x65819a03;
    for (size_t i = links - 1; i > 0; i--) {
        seed ^= seed << 13;
        seed ^= seed >> 17;
        seed ^= seed << 5;
        size_t j = seed % (i + 1);
        uint32_t swap = order[i];
        order[i] = order[j];
        order[j] = swap;
    }
    for (int h = 0; h < 2; h++) {
        // Guard pages keep the observed mapping from coalescing with its neighbors.
        unsigned char *reservation = mmap(NULL, reservation_size, PROT_NONE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
        if (reservation == MAP_FAILED)
            fail("mmap");
        unsigned char *data = reservation + page;
        if (mprotect(data, bytes, PROT_READ | PROT_WRITE) != 0 || madvise(data, bytes, MADV_NOHUGEPAGE) != 0)
            fail("prepare mapping");
        pin(nodes[h].cpu);
        // These stores are the first accesses to the measured pages.
        for (size_t j = 0; j < links; j++) {
            uint32_t *entry = (uint32_t *)(data + (size_t)order[j] * link_spacing);
            *entry = order[(j + 1) % links];
        }
        printf("first touch cpu=%d node=%d\n", nodes[h].cpu, nodes[h].node);
        unsigned long before = residency(data, nodes[h].node, "before");
        if (before != bytes / page) {
            fputs("Page placement did not match the first-touch hypothesis. Check the active policy and memory availability.\n", stderr);
            return EXIT_FAILURE;
        }
        chase(data, order[0], nodes[0], nodes[h].node);
        chase(data, order[0], nodes[1], nodes[h].node);
        unsigned long after = residency(data, nodes[h].node, "after");
        if (after != before)
            puts("Placement changed during the measurements; check balancing or migration.");
        if (munmap(reservation, reservation_size) != 0)
            fail("munmap");
    }
    free(order);
    return EXIT_SUCCESS;
}
