using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Persons;

public static class PersonErrors
{
    public static readonly ApiError InvalidCursor = new("person.invalid_cursor", "Invalid cursor");

    public static readonly ApiError PersonNotFound = new("person.not_found", "Person not found");
}
