namespace DavidHome.MediaLibrary.Reporting.Tests;

internal static class PlexWatchTimePayloads
{
    internal const string Statistics = """
        {"MediaContainer":{"size":11,"Account":[{"id":100,"name":"Owner"},{"id":66,"name":"Statistics viewer"}],"StatisticsMedia":[
          {"accountID":"100","deviceID":"1","at":"1767225600","timespan":"0","metadataType":"1","duration":"3600"},
          {"accountID":1,"deviceID":1,"at":1767225600,"timespan":0,"metadataType":1,"duration":3600},
          {"accountID":100,"deviceID":2,"at":1767225600,"timespan":0,"metadataType":4,"duration":7200},
          {"accountID":42,"deviceID":1,"at":1483228800,"timespan":0,"metadataType":1,"duration":7200},
          {"accountID":42,"deviceID":1,"at":1767225600,"timespan":0,"metadataType":4,"duration":5400},
          {"accountID":42,"deviceID":2,"at":1767225600,"timespan":0,"metadataType":1,"duration":1800},
          {"accountID":42,"deviceID":2,"at":1767225600,"timespan":0,"metadataType":1,"duration":1800},
          {"accountID":42,"deviceID":1,"at":1767225600,"timespan":3,"metadataType":4,"duration":999999},
          {"accountID":100,"deviceID":1,"at":1767225600,"timespan":0,"metadataType":10,"duration":999999},
          {"accountID":43,"deviceID":1,"at":1767225600,"timespan":0,"metadataType":1,"duration":0},
          {"accountID":66,"deviceID":1,"at":1767225600,"timespan":0,"metadataType":4,"duration":3600}
        ]}}
        """;
}
