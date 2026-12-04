using System.Security.Authentication;
using System.Security.Cryptography;
using MySqlConnector;
using Npgsql;

namespace ReapDeep.Migrations;

public static class ConnectErrors
{
    public static bool IsPermanent(Exception exception)
    {
        for (var ex = exception; ex is not null; ex = ex.InnerException)
        {
            if (ex is PostgresException { SqlState: "28P01" or "28000" }) return true;
            if (ex is MySqlException { ErrorCode: MySqlErrorCode.AccessDenied }) return true;
            if (ex is AuthenticationException or CryptographicException) return true;
        }
        return false;
    }
}
