/*
 * Copyright © 2026 Stony Grey LLC.
 * SPDX-License-Identifier: MIT
 *
 * The parts of the test server that Kconfig does not supply: a group of
 * statistics, the handler of one setting, the LittleFS mount, and the
 * Bluetooth advertisement. MCUmgr registers its own command groups and
 * transports at start.
 */

#include <string.h>

#include <zephyr/bluetooth/bluetooth.h>
#include <zephyr/bluetooth/conn.h>
#include <zephyr/fs/fs.h>
#include <zephyr/fs/littlefs.h>
#include <zephyr/kernel.h>
#include <zephyr/mgmt/mcumgr/transport/smp_bt.h>
#include <zephyr/settings/settings.h>
#include <zephyr/stats/stats.h>
#include <zephyr/storage/flash_map.h>

/* Statistics group "server": seconds since start, the number of Bluetooth
 * connections opened since start, and the number open now. A test reads
 * them over the serial port to learn the device's side of a connection.
 */
STATS_SECT_START(server_stats)
STATS_SECT_ENTRY(seconds)
STATS_SECT_ENTRY(connections)
STATS_SECT_ENTRY(connected)
STATS_SECT_END;

STATS_NAME_START(server_stats)
STATS_NAME(server_stats, seconds)
STATS_NAME(server_stats, connections)
STATS_NAME(server_stats, connected)
STATS_NAME_END(server_stats);

STATS_SECT_DECL(server_stats) server_stats;

/* The setting "test/value": up to 32 bytes, which is the longest value the
 * settings group reads with its default configuration.
 */
static uint8_t test_value[32];
static size_t test_value_len;

static int test_get(const char *key, char *buf, int buf_len)
{
	if (strcmp(key, "value") != 0) {
		return -ENOENT;
	}

	int len = MIN((size_t)buf_len, test_value_len);

	memcpy(buf, test_value, len);
	return len;
}

static int test_set(const char *key, size_t len, settings_read_cb read_cb, void *cb_arg)
{
	if (strcmp(key, "value") != 0) {
		return -ENOENT;
	}
	if (len > sizeof(test_value)) {
		return -EINVAL;
	}

	/* settings_delete() calls this handler with a length of 0. */
	ssize_t read = len == 0 ? 0 : read_cb(cb_arg, test_value, len);

	if (read < 0) {
		return (int)read;
	}
	test_value_len = read;
	return 0;
}

static int test_export(int (*cb)(const char *name, const void *value, size_t val_len))
{
	return test_value_len == 0 ? 0 : cb("test/value", test_value, test_value_len);
}

SETTINGS_STATIC_HANDLER_DEFINE(test, "test", test_get, test_set, NULL, test_export);

FS_LITTLEFS_DECLARE_DEFAULT_CONFIG(storage);
static struct fs_mount_t mount = {
	.type = FS_LITTLEFS,
	.fs_data = &storage,
	.storage_dev = (void *)FIXED_PARTITION_ID(storage_partition),
	.mnt_point = "/lfs1",
};

static const struct bt_data advertisement[] = {
	BT_DATA_BYTES(BT_DATA_FLAGS, (BT_LE_AD_GENERAL | BT_LE_AD_NO_BREDR)),
	BT_DATA_BYTES(BT_DATA_UUID128_ALL, SMP_BT_SVC_UUID_VAL),
};

static const struct bt_data scan_response[] = {
	BT_DATA(BT_DATA_NAME_COMPLETE, CONFIG_BT_DEVICE_NAME, sizeof(CONFIG_BT_DEVICE_NAME) - 1),
};

static struct k_work advertise_work;

static void advertise(struct k_work *work)
{
	bt_le_adv_start(BT_LE_ADV_CONN_FAST_1, advertisement, ARRAY_SIZE(advertisement),
			scan_response, ARRAY_SIZE(scan_response));
}

/* The stack calls this when a connection's memory is free again, which is
 * the earliest point at which connectable advertising can restart.
 */
static void recycled(void)
{
	k_work_submit(&advertise_work);
}

static void connected(struct bt_conn *conn, uint8_t err)
{
	if (err == 0) {
		STATS_INC(server_stats, connections);
		STATS_INC(server_stats, connected);
	}
}

static void disconnected(struct bt_conn *conn, uint8_t reason)
{
	STATS_INCN(server_stats, connected, -1);
}

BT_CONN_CB_DEFINE(connection_callbacks) = {
	.connected = connected,
	.disconnected = disconnected,
	.recycled = recycled,
};

int main(void)
{
	STATS_INIT_AND_REG(server_stats, STATS_SIZE_32, "server");

	/* fs_mount() formats the partition if it holds no LittleFS volume. */
	fs_mount(&mount);
	settings_subsys_init();
	settings_load();

	k_work_init(&advertise_work, advertise);
	if (bt_enable(NULL) == 0) {
		k_work_submit(&advertise_work);
	}

	while (true) {
		k_sleep(K_SECONDS(1));
		STATS_INC(server_stats, seconds);
	}
	return 0;
}
