pub mod archive;
pub mod config;
pub mod files;
pub mod steam;
pub mod transaction;

pub type Result<T> = std::result::Result<T, Box<dyn std::error::Error + Send + Sync>>;
