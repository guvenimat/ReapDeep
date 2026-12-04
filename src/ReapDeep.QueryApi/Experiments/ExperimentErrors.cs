using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Experiments;

public static class ExperimentErrors
{
    public static readonly ApiError FlagIdRequired = new("experiment.flag_id_required", "flag_id is required");

    public static ApiError TooManyExperiments(object? maxExperimentsPerProject) =>
        new("experiment.too_many_experiments", $"A project can have at most {maxExperimentsPerProject} experiments");

    public static ApiError DescriptionCharacters(object? maxDescriptionLength) =>
        new("experiment.description_characters", $"description can be at most {maxDescriptionLength} characters");

    public static readonly ApiError StartDateCannotRemovedOnceExperiment = new("experiment.start_date_cannot_removed_once_experiment", "start_date cannot be removed once the experiment has started");

    public static readonly ApiError EndDateMustAfterStartDate = new("experiment.end_date_must_after_start_date", "end_date must be after start_date");

    public static ApiError ExperimentRunDays(object? maxRangeDays) =>
        new("experiment.experiment_run_days", $"An experiment can run for at most {maxRangeDays} days");

    public static readonly ApiError ExperimentNotFound = new("experiment.not_found", "Experiment not found");

    public static ApiError FlagNotInProject(object? flagId) =>
        new("experiment.flag_not_in_project", $"Flag {flagId} not found in this project");

    public static readonly ApiError FlagExperimentChangedWhileDraft = new("experiment.flag_experiment_changed_while_draft", "The flag of an experiment can only be changed while it is a draft");

    public static readonly ApiError ExperimentChangedWhileSavingReloadTry = new("experiment.experiment_changed_while_saving_reload_try", "The experiment changed while saving; reload it and try again");

    public static ApiError DraftExperimentStarted(object? status) =>
        new("experiment.draft_experiment_started", $"Only a draft experiment can be started (this one is {status})");

    public static readonly ApiError ExperimentCouldStartedEndDatePassed = new("experiment.experiment_could_started_end_date_passed", "The experiment could not be started: its end date has passed or it is no longer a draft");

    public static ApiError RunningExperimentStopped(object? status) =>
        new("experiment.running_experiment_stopped", $"Only a running experiment can be stopped (this one is {status})");

    public static readonly ApiError ExperimentLongerRunning = new("experiment.experiment_longer_running", "The experiment is no longer running");

    public static readonly ApiError StopExperimentBeforeDeleting = new("experiment.stop_experiment_before_deleting", "Stop the experiment before deleting it");
}
