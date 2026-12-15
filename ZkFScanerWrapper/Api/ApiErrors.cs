using ZkFScanerWrapper.Application;

namespace ZkFScanerWrapper.Api
{
    public sealed record ApiError(ErrorCode Code, string Message);
    public static class ApiErrors
    {
        public static IResult Error(int status, ErrorCode code) =>
            Results.Json(new ApiError(code, MessageFor(code)), ContractJson.Options, statusCode: status);

        private static string MessageFor(ErrorCode code) => code switch
        {
            ErrorCode.InvalidRequest => "The request is not valid.",
            ErrorCode.OriginNotAllowed => "Origin not allowed.",
            ErrorCode.CaptureInProgress => "Another capture is already in progress.",
            ErrorCode.SessionNotFound => "Session not found.",
            ErrorCode.TooManyConnections => "Too many open event streams.",
            _ => "Unexpected error."
        };
    }
}
