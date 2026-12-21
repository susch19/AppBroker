namespace IoBrokerHistoryImporter;

public interface IHeaterConfigModel
{
    DayOfWeek DayOfWeek { get; set; }
    DateTime TimeOfDay { get; set; }
    double Temperature { get; set; }
}
