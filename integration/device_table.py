"""Write src/S7CommPlus/devices.tsv, s7commplus's order number to module name table.

    python integration/device_table.py > src/S7CommPlus/devices.tsv
"""

from s7commplus.devices import DEVICE_NAMES

print("# Order number -> module name, from s7commplus devices.py DEVICE_NAMES (checked against an export of TIA Portal")
print("# V21.1's device catalog; not verified against a live PLC except 6ES7 512-1SM03-0AB0). integration/device_table.py")
for order_number, name in DEVICE_NAMES.items():
    print(f"{order_number}\t{name}")
