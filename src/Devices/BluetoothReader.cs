using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace BitDo.Devices;

// Separate from KeyboardState: no profile, raw HID responses or backup can be inferred from GATT.
public enum ChargeState { Unknown, Charging, Discharging, Inactive, Full }
public sealed record BluetoothInfo(string? Firmware, byte? BatteryLevel, ChargeState Charge = ChargeState.Unknown);

public static class BluetoothReader
{
    public static async Task<BluetoothInfo> ReadAsync(HidDevice device, CancellationToken token)
    {
        if (device.BluetoothAddress is not ulong address) throw new NotSupportedException(device.Model);
        token.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            // Some Windows Bluetooth operations can outlive a cancellation request.
            return await ReadDeviceAsync(device, address, limit.Token).WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("Bluetooth LE");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or NotSupportedException)
        {
            throw new IOException("Bluetooth LE", ex);
        }
    }

    private static async Task<BluetoothInfo> ReadDeviceAsync(HidDevice device, ulong address, CancellationToken token)
    {
        using var keyboard = await BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(token);
        if (keyboard == null || keyboard.ConnectionStatus != BluetoothConnectionStatus.Connected)
            throw new IOException("Bluetooth disconnected");
        var result = await keyboard.GetGattServicesAsync().AsTask(token);
        if (result.Status != GattCommunicationStatus.Success) throw new IOException(result.Status.ToString());
        var services = result.Services;
        try
        {
            var info = services.FirstOrDefault(s => s.Uuid == GattServiceUuids.DeviceInformation);
            var battery = services.FirstOrDefault(s => s.Uuid == GattServiceUuids.Battery);
            if (info == null) throw new InvalidDataException("Device Information");
            var identity = await ReadValueAsync(info, GattCharacteristicUuids.PnpId, token);
            var firmware = await ReadValueAsync(info, GattCharacteristicUuids.FirmwareRevisionString, token);
            var level = await ReadValueAsync(battery, GattCharacteristicUuids.BatteryLevel, token);
            if (keyboard.ConnectionStatus != BluetoothConnectionStatus.Connected)
                throw new IOException("Bluetooth disconnected");
            var parsed = Parse(device, identity, firmware, level);
            // Optional BAS 1.1 Battery Level Status. Older keyboards may only expose 2A19.
            using var optional = CancellationTokenSource.CreateLinkedTokenSource(token);
            optional.CancelAfter(750);
            try
            {
                var status = await ReadValueAsync(battery, new Guid("00002bed-0000-1000-8000-00805f9b34fb"), optional.Token)
                    .WaitAsync(optional.Token);
                parsed = WithStatus(parsed, status);
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is COMException or InvalidOperationException or OperationCanceledException or UnauthorizedAccessException or NotSupportedException)
            {
                // The optional status must not discard a valid Battery Level.
            }
            token.ThrowIfCancellationRequested();
            if (keyboard.ConnectionStatus != BluetoothConnectionStatus.Connected)
                throw new IOException("Bluetooth disconnected");
            return parsed;
        }
        finally
        {
            foreach (var service in services) service.Dispose();
        }
    }

    private static async Task<byte[]> ReadValueAsync(GattDeviceService? service, Guid id, CancellationToken token)
    {
        if (service == null) return [];
        token.ThrowIfCancellationRequested();
        var result = await service.GetCharacteristicsForUuidAsync(id).AsTask(token);
        if (result.Status != GattCommunicationStatus.Success || result.Characteristics.Count != 1) return [];
        var value = await result.Characteristics[0].ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(token);
        return value.Status == GattCommunicationStatus.Success ? value.Value.ToArray() : [];
    }

    internal static BluetoothInfo WithStatus(BluetoothInfo reading, ReadOnlySpan<byte> status)
    {
        if (status.Length < 3 || status[0] > 7 || (status[1] & 1) == 0) return reading;
        // Flags, Power State, optional Identifier (2 bytes), Battery Level, Additional Status.
        int offset = 3 + (status[0] & 1) * 2;
        bool hasLevel = (status[0] & 2) != 0;
        if (status.Length != offset + (hasLevel ? 1 : 0) + ((status[0] >> 2) & 1)) return reading;
        return reading with
        {
            BatteryLevel = reading.BatteryLevel ?? (hasLevel && status[offset] <= 100 ? status[offset] : null),
            Charge = (ChargeState)((status[1] >> 5) & 3)
        };
    }

    internal static BluetoothInfo Parse(HidDevice device, ReadOnlySpan<byte> identity,
        ReadOnlySpan<byte> firmware, ReadOnlySpan<byte> battery)
    {
        if (identity is not [2, 0xC8, 0x2D, 9, 0x52, _, _] ||
            BinaryPrimitives.ReadUInt16LittleEndian(identity[5..]) != device.Revision)
            throw new InvalidDataException("Bluetooth PnP ID");
        string? version = firmware.Length is > 0 and <= 32 && !firmware.ContainsAnyExceptInRange((byte)32, (byte)126)
            ? Encoding.ASCII.GetString(firmware) : null;
        return new(version, battery is [<= 100] ? battery[0] : null);
    }
}
