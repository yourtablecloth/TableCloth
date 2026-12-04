using Spork.Components;
using Spork.ViewModels;
using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using TableCloth;
using TableCloth.Models.UserData;
using TableCloth.Resources;

namespace Spork.Steps.Implementations
{
    public sealed class PackageInstallStep : StepBase<PackageInstallItemViewModel>
    {
        public PackageInstallStep(
            ISharedLocations sharedLocations,
            IHttpClientFactory httpClientFactory,
            IInstallRecordStore installRecordStore)
        {
            _sharedLocations = sharedLocations;
            _httpClientFactory = httpClientFactory;
            _installRecordStore = installRecordStore;
        }

        private readonly ISharedLocations _sharedLocations;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IInstallRecordStore _installRecordStore;

        public override Task<bool> EvaluateRequiredStepAsync(PackageInstallItemViewModel viewModel, CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public override async Task LoadContentForStepAsync(PackageInstallItemViewModel viewModel, Action<double> progressCallback, CancellationToken cancellationToken = default)
        {
            var downloadFolderPath = _sharedLocations.GetDownloadDirectoryPath();

            // URL에서 파일 확장자를 추출하여 적절한 확장자 사용
            var extension = GetFileExtensionFromUrl(viewModel.PackageUrl);
            var tempFileName = $"installer_{Guid.NewGuid():n}{extension}";
            var tempFilePath = System.IO.Path.Combine(downloadFolderPath, tempFileName);

            viewModel.DownloadedFilePath = tempFilePath;

            if (File.Exists(tempFilePath))
                File.Delete(tempFilePath);

            var httpClient = _httpClientFactory.CreateGoogleChromeMimickedHttpClient();

            // Note: HttpClient.GetStreamAsync로는 Content-Length 헤더 값을 스트림 길이로 받지 못함.
            using (var response = await httpClient.GetAsync(viewModel.PackageUrl, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var remoteStream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using (var fileStream = File.OpenWrite(tempFilePath))
                {
                    await remoteStream.CopyStreamWithProgressAsync(
                        fileStream, new Progress<double>(progressCallback),
                        81920, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        public override async Task PlayStepAsync(PackageInstallItemViewModel viewModel, Action<double> progressCallback, CancellationToken cancellationToken = default)
        {
            var tempFilePath = viewModel.DownloadedFilePath;
            var psi = CreateProcessStartInfo(tempFilePath, viewModel.Arguments);

            var cpSource = new TaskCompletionSource<int>();
            using (var process = new Process() { StartInfo = psi, })
            {
                process.EnableRaisingEvents = true;
                process.Exited += (_sender, _e) =>
                {
                    var realSender = _sender as Process;
                    cpSource.TrySetResult(realSender.ExitCode);
                };

                if (!process.Start())
                    TableClothAppException.Throw(ErrorStrings.Error_Package_CanNotStart);

                // 프로세스가 이미 종료된 경우를 처리 (레이스 컨디션 방지)
                if (process.HasExited)
                    cpSource.TrySetResult(process.ExitCode);

                using (cancellationToken.Register(() => cpSource.TrySetCanceled(cancellationToken)))
                {
                    await cpSource.Task.ConfigureAwait(false);
                }
            }

            // 설치 성공(예외 미발생) 시점에 fingerprint 기록. 다음 진입부터 StepsComposer 가 본 패키지를
            // 건너뛴다. AddInstalledFingerprint 는 lock 으로 보호되며 추가 시 ScheduleSave 자동 호출.
            _installRecordStore.AddInstalledFingerprint(
                PackageFingerprints.ForPackage(viewModel.PackageUrl, viewModel.Arguments));
        }

        /// <summary>
        /// URL에서 파일 확장자를 추출합니다.
        /// </summary>
        /// <param name="url">패키지 다운로드 URL</param>
        /// <returns>파일 확장자 (기본값: .exe)</returns>
        internal static ProcessStartInfo CreateProcessStartInfo(string filePath, string arguments)
        {
            var extension = Path.GetExtension(filePath);

            if (string.Equals(extension, ".msi", StringComparison.OrdinalIgnoreCase))
            {
                var msiexecPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "msiexec.exe");
                var msiArguments = $"/i \"{filePath}\"";
                if (!string.IsNullOrWhiteSpace(arguments))
                    msiArguments += $" {arguments}";

                return new ProcessStartInfo(msiexecPath, msiArguments) { UseShellExecute = false };
            }

            if (string.Equals(extension, ".vbs", StringComparison.OrdinalIgnoreCase))
            {
                var wscriptPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "wscript.exe");
                var scriptArguments = $"\"{filePath}\"";
                if (!string.IsNullOrWhiteSpace(arguments))
                    scriptArguments += $" {arguments}";

                return new ProcessStartInfo(wscriptPath, scriptArguments) { UseShellExecute = false };
            }

            return new ProcessStartInfo(filePath, arguments) { UseShellExecute = false };
        }

        internal static string GetFileExtensionFromUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return ".exe";

            try
            {
                var uri = new Uri(url, UriKind.Absolute);
                var path = uri.AbsolutePath;

                // 쿼리 문자열 제거
                var queryIndex = path.IndexOf('?');
                if (queryIndex >= 0)
                    path = path.Substring(0, queryIndex);

                var extension = Path.GetExtension(path);

                // 지원하는 확장자인 경우 해당 확장자 반환
                if (string.Equals(extension, ".msi", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(extension, ".vbs", StringComparison.OrdinalIgnoreCase))
                {
                    return extension.ToLowerInvariant();
                }
            }
            catch
            {
                // URL 파싱 실패 시 기본값 사용
            }

            return ".exe";
        }

        public override bool ShouldSimulateWhenDryRun
            => true;
    }
}
