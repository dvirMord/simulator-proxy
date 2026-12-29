using proxy_simulator.Config;
using proxy_simulator.Constants;
using proxy_simulator.DTOs;
using proxy_simulator.Interfaces;
using static proxy_simulator.Constants.ServicesConstants.SQlite;
using static proxy_simulator.Constants.ServicesConstants.SQlite.ChannelType;
using static proxy_simulator.DTOs.DevicesDTOs;

namespace proxy_simulator.Services
{
    public class DeviceService : IDeviceService
    {
        //==================Simulators Services=========================
        private readonly IMultimediaServiceAPI _multimediaServiceAPI;
        private readonly ITelemetryServiceAPI _telemetryServiceAPI;
        private readonly IDBService _dBService;
        private readonly ILogger<DeviceService> _logger;
        
        //=========================END==================================

        public DeviceService(
            ILogger<DeviceService> logger,
            IMultimediaServiceAPI multimediaServiceAPI,
            ITelemetryServiceAPI telemetryServiceAPI,
            IDBService dBService)
        {
            this._multimediaServiceAPI = multimediaServiceAPI;
            this._telemetryServiceAPI = telemetryServiceAPI;
            this._logger = logger;
            this._dBService = dBService;
        }

        //=================Interface Implementations====================
        public async Task<bool> AddDevice(DevicesDTOs.AddDevice requestDto)
        {
            await using var multimediaStream = requestDto.MultimediaFile.OpenReadStream();
            await using var telemetryStream = requestDto.TelemetryFile.OpenReadStream();

            int multimediaSourceFileId = await _multimediaServiceAPI.UploadFileAsync(
                multimediaStream,
                requestDto.MultimediaFile.FileName
            );

            int telemetrySourceFileId = await _telemetryServiceAPI.UploadKlvFileAsync(
                telemetryStream,
                requestDto.TelemetryFile.FileName
            );

            await this._dBService.InsertDeviceAsync(requestDto.DeviceName);
            await this._dBService.InsertChannelAsync(ChannelType.Multimedia, multimediaSourceFileId, requestDto.DeviceName);
            await this._dBService.InsertChannelAsync(ChannelType.Telemetry, telemetrySourceFileId, requestDto.DeviceName);

            return true;
        }

        public async Task<bool> RemoveDevice(DevicesDTOs.RemoveDevice requestDto)
        {
            IEnumerable<ChannelSimInfo> deviceChannels = await this._dBService.GetChannelSimsByDeviceNameAsync(requestDto.deviceName);

            if (deviceChannels == null || !deviceChannels.Any())
            {
                return false;
            }

            foreach (ChannelSimInfo channel in deviceChannels)
            {
                switch (channel.Type)
                {
                    case ChannelType.Telemetry:
                        bool telemetryDeleted = await this._telemetryServiceAPI.DeleteKlvFileAsync(
                            new DTOs.TelemetryApiDTO.DeleteFileDTO { SimId = channel.SimId }
                        );
                        if (!telemetryDeleted)
                        {
                            throw new InvalidOperationException(
                                string.Format(ServicesLogs.Device.EXC_REMOVE_DEVICE_FAILED, requestDto.deviceName)
                            );
                        }
                        break;

                    case ChannelType.Multimedia:
                        bool multimediaDeleted = await this._multimediaServiceAPI.DeleteFileAsync(
                            new DTOs.MultimediaApiDTO.DeleteFileDTO { SimId = channel.SimId }
                        );
                        if (!multimediaDeleted)
                        {
                            throw new InvalidOperationException(
                                string.Format(ServicesLogs.Device.EXC_REMOVE_DEVICE_FAILED, requestDto.deviceName)
                            );
                        }
                        break;

                    default:
                        this._logger.LogWarning(ServicesLogs.Device.UNKNOWN_CHANNEL_TYPE,
                            channel.Type, channel.SimId, requestDto.deviceName);
                        break;
                }
            }
            bool isDeletedFromDb = await this._dBService.DeleteDeviceAsync(requestDto.deviceName);
            if (!isDeletedFromDb)
            {
                throw new InvalidOperationException(
                    string.Format(ServicesLogs.Device.EXC_REMOVE_DEVICE_FAILED, requestDto.deviceName)
                );
            }

            return true;
        }

        public async Task<List<RtspStreamToSimId>> StartDeviceChanneles(DevicesDTOs.StartDeviceChanneles requestDto)
        {
            IEnumerable<ChannelSimInfo> deviceChannels = await this._dBService.GetChannelSimsByDeviceNameAsync(requestDto.deviceName);
            if (deviceChannels == null || !deviceChannels.Any())
            {
                return new List<RtspStreamToSimId>();
            }

            // started together, so the video and the telemetry stay in sync
            RtspStreamToSimId?[] streams = await Task.WhenAll(
                deviceChannels.Select(channel => StartChannelAsync(channel, requestDto.deviceName))
            );

            return streams.OfType<RtspStreamToSimId>().ToList();
        }

        private async Task<RtspStreamToSimId?> StartChannelAsync(ChannelSimInfo channel, string deviceName)
        {
            switch (channel.Type)
            {
                case ChannelType.Telemetry:
                    await this._telemetryServiceAPI.StartStreamAsync(
                        new DTOs.TelemetryApiDTO.StartStreamDTO
                        {
                            SimId = channel.SimId,
                            DroneId = GetDroneId(deviceName)
                        }
                    );
                    return null;

                case ChannelType.Multimedia:
                    string rtspStream = await this._multimediaServiceAPI.StartStreamAsync(
                        new DTOs.MultimediaApiDTO.StartStreamDTO { SimId = channel.SimId }
                    );

                    return new RtspStreamToSimId
                    {
                        SimId = channel.SimId,
                        rtspStream = rtspStream
                    };

                default:
                    this._logger.LogWarning(ServicesLogs.Device.UNKNOWN_CHANNEL_TYPE,
                        channel.Type, channel.SimId, deviceName);
                    return null;
            }
        }

        public async Task<IEnumerable<string>> GetAllDevicesAsync()
        {
            return await this._dBService.GetAllDevicesAsync();
        }

        public async Task<bool> StopDeviceChanneles(DevicesDTOs.StopDeviceChanneles requestDto)
        {
            IEnumerable<ChannelSimInfo> deviceChannels = await this._dBService.GetChannelSimsByDeviceNameAsync(requestDto.deviceName);

            if (deviceChannels == null || !deviceChannels.Any())
            {
                return false;
            }

            foreach (ChannelSimInfo channel in deviceChannels)
            {
                switch (channel.Type)
                {
                    case ChannelType.Telemetry:
                        await this._telemetryServiceAPI.StopStreamAsync(
                            new DTOs.TelemetryApiDTO.StopStreamDTO { SimId = channel.SimId }
                        );
                        break;

                    case ChannelType.Multimedia:
                        await this._multimediaServiceAPI.StopStreamAsync(
                            new DTOs.MultimediaApiDTO.StopStreamDTO { SimId = channel.SimId }
                        );
                        break;

                    default:
                        this._logger.LogWarning(ServicesLogs.Device.UNKNOWN_CHANNEL_TYPE,
                            channel.Type, channel.SimId, requestDto.deviceName);
                        break;
                }
            }

            return true;
        }

        public async Task<List<RtspStreamToSimId>> StartAllDevicesChannelsAsync()
        {
            IEnumerable<string> devices = await this._dBService.GetAllDevicesAsync();
            List<RtspStreamToSimId> streams = new List<RtspStreamToSimId>();

            if (devices == null || !devices.Any())
            {
                return streams;
            }

            foreach (string deviceName in devices)
            {
                List<RtspStreamToSimId> deviceStreams = await StartDeviceChanneles(new DevicesDTOs.StartDeviceChanneles
                {
                    deviceName = deviceName
                });

                if (deviceStreams != null && deviceStreams.Count > 0)
                {
                    streams.AddRange(deviceStreams);
                }
            }

            return streams;
        }

        public async Task<bool> StopAllDevicesChannelsAsync()
        {
            IEnumerable<string> devices = await this._dBService.GetAllDevicesAsync();
            if (devices == null || !devices.Any())
            {
                return false;
            }

            foreach (string deviceName in devices)
            {
                await StopDeviceChanneles(new DevicesDTOs.StopDeviceChanneles { deviceName = deviceName });
            }

            return true;
        }

        public async Task<IEnumerable<MultimediaApiDTO.ChannelDTO>> GetActiveStreamsAsync(CancellationToken ct = default)
        {
            return await this._multimediaServiceAPI.GetActiveStreamsAsync(ct);
        }

        // the drone's id in uav-manager
        private string? GetDroneId(string deviceName)
        {
            string? droneId = AppConfig.Configuration.GetSection(ProgramConstants.DRONE_IDS_SECTION)[deviceName];
            if (droneId is null)
            {
                this._logger.LogWarning(ServicesLogs.Device.DRONE_ID_MISSING, deviceName);
            }

            return droneId;
        }
    }
}