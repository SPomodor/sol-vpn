namespace Sol.Core.Routing;

public enum RouteKind { Domain, FullDomain, Keyword, Ip, Geosite, Geoip, Process, CustomSet }
public enum RouteAction { Proxy, Direct, Zapret, Auto, Reject }
public sealed record RouteRule(string Id, RouteKind Kind, string Value, RouteAction Action, bool Enabled = true);
public sealed record DomainSet(string Name, string[] Domains);
