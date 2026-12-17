"""Flash an existing Esp32RemoteAgent image plus a per-board NVS partition."""
import hashlib
import json
import os
from pathlib import Path
import struct
import sys
import tempfile

import esptool
from esp_idf_nvs_partition_gen import nvs_partition_gen as nvs


def prepare(folder, cfg, output):
    boot = folder / 'bootloader/bootloader.bin'
    table = folder / 'partition_table/partition-table.bin'
    app = folder / 'Esp32RemoteAgent.bin'
    entries = table.read_bytes()
    for index, expected in [(0, (0x50aa, 1, 2, 0x9000, 0x6000, b'nvs')),
                            (2, (0x50aa, 0, 0, 0x10000, 0x100000, b'factory'))]:
        row = struct.unpack_from('<HBBII16s', entries, index * 32)
        if (*row[:-1], row[-1].rstrip(b'\0')) != expected:
            raise ValueError('分区布局不匹配，已停止写入。')
    for path, limit in [(boot, 0x8000), (app, 0x100000)]:
        header = path.read_bytes()[:24]
        if len(header) != 24 or header[0] != 0xe9 or header[12:14] != b'\x09\x00' or path.stat().st_size > limit:
            raise ValueError('无效的 ESP32-S3 镜像 ' + path.name)
    if len(entries) > 4096:
        raise ValueError('分区表过大')
    metadata = folder / 'config/sdkconfig.json'
    if metadata.exists():
        tunnels = json.loads(metadata.read_text(encoding='utf8'))['REMOTE_AGENT_MAX_TUNNELS']
    elif hashlib.sha256(app.read_bytes()).hexdigest() == 'a7ef2eb0df4519ac0ebb83840b77eb2c698ee40895308a443f3aa1acb22de53b':
        tunnels = 24
    else:
        raise ValueError('无法确定隧道数，请选择含 config/sdkconfig.json 的 build 目录。')
    if tunnels != cfg['MaxTunnels']:
        raise ValueError(f'当前固件支持 {tunnels} 路隧道，更改隧道数需先编译一次。')

    with output.open('wb') as stream, nvs.nvs_open(stream, nvs.check_size('0x6000'), nvs.Page.VERSION2) as partition:
        nvs.write_entry(partition, 'remote_cfg', 'namespace', '', '')
        for key, field in [('wifi_ssid','WifiSsid'), ('wifi_pass','WifiPassword'), ('server','ServerHost'),
                           ('board_id','BoardId'), ('board_key','BoardKey')]:
            nvs.write_entry(partition, key, 'data', 'string', cfg[field])
    if output.stat().st_size != 0x6000:
        raise ValueError('NVS 大小不匹配')
    return ['--chip', 'esp32s3', '--port', cfg['Port'], '--baud', '460800', 'write_flash',
            *(['--erase-all'] if cfg['EraseFlash'] else []), '--flash_size', 'detect',
            '0x0', str(boot), '0x8000', str(table), '0x9000', str(output), '0x10000', str(app)]


def flash(cfg):
    board = cfg['BoardId']
    history = Path(os.environ['LOCALAPPDATA']) / 'Esp32RemoteAgent/Boards'
    history.mkdir(parents=True, exist_ok=True)
    record = history / ('id-' + board.upper() + '.txt')
    with tempfile.TemporaryDirectory() as tmp:
        args = prepare(Path(cfg['ImageFolder']), cfg, Path(tmp) / 'nvs.bin')
        with record.open('x', encoding='utf8') as f:
            f.write(f"{board} {cfg['Port']} RESERVED")
            f.flush()
            os.fsync(f.fileno())
        esptool.main(args)
        with record.open('a', encoding='utf8') as f:
            f.write(' SUCCESS')
    print('[firmware] FLASH_OK ' + board)


if __name__ == '__main__':
    flash(json.load(sys.stdin))
