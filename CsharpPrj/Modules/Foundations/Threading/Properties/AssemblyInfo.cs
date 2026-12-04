using System.Runtime.CompilerServices;

// 唯一产品发券点位于内核 WorkTicketIssuer；产品程序集不得直接构造 WorkTicket。
// 只有测试友元可以直接构造非法/边界票据（负对照载体）。
[assembly: InternalsVisibleTo("Threading.Tests")]
