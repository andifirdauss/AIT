namespace AIThread.Service.Models;

public sealed class DeploymentConflictException(string message) : AppValidationException(message);
