using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace NavisHelper.AI
{
    internal static class Program
    {
        private static async Task<int> Main()
        {
            AiWorkerRequestEnvelope request = null;
            AiWorkerResponseEnvelope response;
            try
            {
                // Console.In can perform synchronous reads even through ReadAsync.
                var input = await Task.Run(() => AiWorkerInput.ReadBoundedAsync(Console.In, 8 * 1024 * 1024))
                    .WaitAsync(TimeSpan.FromSeconds(60))
                    .ConfigureAwait(false);
                request = JsonConvert.DeserializeObject<
                    AiWorkerRequestEnvelope>(input);
                var key = Environment.GetEnvironmentVariable(
                    AiWorkerProtocol.KeyEnvironmentVariable);
                using (var client = new OpenRouterClient())
                {
                    response = await new AiWorkerRequestHandler(client)
                        .HandleAsync(
                            request,
                            key,
                            CancellationToken.None)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is JsonException ||
                exception is InvalidDataException || exception is TimeoutException)
            {
                response = AiWorkerResponseEnvelope.Failure(
                    request,
                    OpenRouterFailureKind.ProtocolMismatch);
            }
            catch (Exception)
            {
                Console.Error.WriteLine("worker_internal_error");
                response = AiWorkerResponseEnvelope.Failure(
                    request,
                    OpenRouterFailureKind.WorkerInternalFailure);
            }

            Console.Out.WriteLine(AiWorkerProtocol.SerializeResponse(response));
            return 0;
        }
    }
}
